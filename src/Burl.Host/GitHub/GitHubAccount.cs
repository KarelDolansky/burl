using Burl.Host.Features.Settings;
using Microsoft.Extensions.Options;

namespace Burl.Host.GitHub;

/// <summary>Where the token Burl uses for github.com comes from.</summary>
public enum GitHubTokenSource
{
    /// <summary>Burl's own sign-in through the device flow.</summary>
    Burl,

    /// <summary>The sign-in of the GitHub CLI.</summary>
    Cli,
}

public enum GitHubSignInState
{
    /// <summary>The user has yet to enter the code on github.com.</summary>
    Waiting,
    SignedIn,
    Expired,
    Denied,
    Failed,
    Cancelled,
}

/// <summary>A device-flow sign-in: the code the user enters on github.com and how far it got.</summary>
/// <param name="State">Where the sign-in is.</param>
/// <param name="UserCode">The code to enter.</param>
/// <param name="VerificationUri">The page to enter it on.</param>
/// <param name="ExpiresAt">When the code stops working.</param>
/// <param name="Problem">Why the sign-in did not succeed.</param>
public sealed record GitHubSignInProgress(GitHubSignInState State, string UserCode, Uri VerificationUri, DateTimeOffset ExpiresAt, string? Problem);

/// <param name="Enabled">GitHub access is on in the configuration; when off, nothing else is checked.</param>
/// <param name="Login">The signed-in user; null when Burl has no usable token.</param>
/// <param name="Source">Where the token comes from.</param>
/// <param name="CanSignIn">A GitHub App is configured, so Burl can sign in on its own.</param>
/// <param name="RemembersSignIn">Burl's own sign-in survives a restart.</param>
/// <param name="CliInstalled">The GitHub CLI is on PATH.</param>
/// <param name="UsesCliSignIn">Without its own sign-in Burl uses the GitHub CLI's.</param>
/// <param name="StoreProblem">Why the credential store of the operating system could not be used.</param>
public sealed record GitHubAccountStatus(
    bool Enabled,
    string? Login,
    GitHubTokenSource? Source,
    bool CanSignIn,
    bool RemembersSignIn,
    bool CliInstalled,
    bool UsesCliSignIn,
    string? StoreProblem);

/// <summary>Burl cannot sign in on its own: GitHub access is off, or no GitHub App is configured for the device flow.</summary>
public sealed class GitHubSignInUnavailableException(string message) : Exception(message);

/// <summary>
/// The github.com account Burl reads with: its own device-flow sign-in, kept in the credential store of the
/// operating system, else the GitHub CLI's. Tokens never leave the backend.
/// </summary>
internal sealed partial class GitHubAccount(
    GitHubAuthClient auth,
    ITokenStore store,
    IGitHubCliToken cli,
    SettingsStore settings,
    IOptions<GitHubOptions> options,
    TimeProvider time,
    IHostApplicationLifetime lifetime,
    ILogger<GitHubAccount> logger) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _signInLock = new();

    private bool _loaded;
    private GitHubCredential? _credential;
    private bool _resolved;
    private SignedInAccount? _account;
    private string? _storeProblem;

    private GitHubSignInProgress? _signIn;
    private CancellationTokenSource? _signInCancellation;

    /// <summary>The background wait for the current sign-in; completed when none runs.</summary>
    internal Task Polling { get; private set; } = Task.CompletedTask;

    public GitHubSignInProgress? SignInProgress
    {
        get
        {
            lock (_signInLock)
            {
                return _signIn;
            }
        }
    }

    /// <summary>The account; without one, looks again, because the user may have signed in with the GitHub CLI meanwhile.</summary>
    /// <exception cref="GitHubUnreachableException">github.com cannot be reached to check the token.</exception>
    public async Task<GitHubAccountStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return new GitHubAccountStatus(false, null, null, false, false, false, false, null);
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_account is null)
            {
                Invalidate();
            }

            var account = await ResolveLockedAsync(cancellationToken);
            var current = await settings.GetAsync(cancellationToken);
            return new GitHubAccountStatus(
                true,
                account?.Login,
                account?.Source,
                options.Value.ClientId is not null,
                store.IsPersistent && _storeProblem is null,
                cli.IsInstalled,
                current.GitHub.UseCliSignIn,
                _storeProblem);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <returns>The token to read github.com with, or <see langword="null"/> when there is none.</returns>
    /// <exception cref="GitHubUnreachableException">github.com cannot be reached.</exception>
    public async Task<string?> GetTokenAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            return null;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            return (await ResolveLockedAsync(cancellationToken))?.Token;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>GitHub refused <paramref name="token"/>; the next request finds the account again.</summary>
    public async Task ReportRefusedAsync(string token, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_account?.Token == token)
            {
                Invalidate();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Starts the device flow; the user enters the returned code on github.com while Burl waits in the background.</summary>
    /// <exception cref="GitHubSignInUnavailableException">GitHub access is off, or no GitHub App is configured.</exception>
    /// <exception cref="GitHubUnreachableException">github.com cannot be reached or refused the client id.</exception>
    public async Task<GitHubSignInProgress> StartSignInAsync(CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled)
        {
            throw new GitHubSignInUnavailableException("GitHub access is turned off in the configuration.");
        }

        var clientId = options.Value.ClientId
            ?? throw new GitHubSignInUnavailableException("Burl has no GitHub App configured to sign in with; sign in with the GitHub CLI (gh auth login) instead.");
        CancelSignIn();
        var authorization = await auth.RequestDeviceCodeAsync(clientId, cancellationToken);
        var waiting = new GitHubSignInProgress(
            GitHubSignInState.Waiting, authorization.UserCode, authorization.VerificationUri, time.GetUtcNow() + authorization.ExpiresIn, Problem: null);

        CancellationTokenSource? previous;
        lock (_signInLock)
        {
            previous = _signInCancellation;
            _signInCancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
            _signIn = waiting;
            Polling = PollAsync(clientId, authorization, waiting, _signInCancellation.Token);
        }

        Cancel(previous);
        return waiting;
    }

    public void CancelSignIn()
    {
        CancellationTokenSource? cancellation;
        lock (_signInLock)
        {
            if (_signIn is { State: GitHubSignInState.Waiting } waiting)
            {
                _signIn = waiting with { State = GitHubSignInState.Cancelled };
            }

            cancellation = _signInCancellation;
            _signInCancellation = null;
        }

        Cancel(cancellation);
    }

    /// <summary>Forgets Burl's sign-in and stops using the GitHub CLI's until <see cref="UseCliSignInAsync"/>.</summary>
    /// <exception cref="TokenStoreUnavailableException">The stored token could not be deleted.</exception>
    public async Task SignOutAsync(CancellationToken cancellationToken)
    {
        CancelSignIn();
        await _gate.WaitAsync(cancellationToken);
        try
        {
            Invalidate();
            _loaded = true;
            _credential = null;
            await settings.SetGitHubAsync(new GitHubSettings(UseCliSignIn: false), cancellationToken);
            await store.DeleteAsync(cancellationToken);
            _storeProblem = null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task UseCliSignInAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            Invalidate();
            await settings.SetGitHubAsync(new GitHubSettings(UseCliSignIn: true), cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        CancelSignIn();
        _gate.Dispose();
    }

    private async Task<SignedInAccount?> ResolveLockedAsync(CancellationToken cancellationToken)
    {
        if (_account?.Source == GitHubTokenSource.Burl && _credential?.NeedsRenewal(time.GetUtcNow()) == true)
        {
            Invalidate();
        }

        if (_resolved)
        {
            return _account;
        }

        if (!_loaded)
        {
            _credential = await LoadLockedAsync(cancellationToken);
            _loaded = true;
        }

        _account = await OwnAccountLockedAsync(cancellationToken) ?? await CliAccountAsync(cancellationToken);
        _resolved = true;
        return _account;
    }

    private async Task<SignedInAccount?> OwnAccountLockedAsync(CancellationToken cancellationToken)
    {
        if (_credential is not { } credential)
        {
            return null;
        }

        if (await RenewLockedAsync(credential) is { } current)
        {
            try
            {
                return new SignedInAccount(current.AccessToken, await auth.GetLoginAsync(current.AccessToken, cancellationToken), GitHubTokenSource.Burl);
            }
            catch (GitHubUnauthorizedException)
            {
                LogOwnSignInRefused(logger);
            }
        }

        _credential = null;
        try
        {
            await store.DeleteAsync(cancellationToken);
        }
        catch (TokenStoreUnavailableException e)
        {
            _storeProblem = e.Message;
        }

        return null;
    }

    private async Task<SignedInAccount?> CliAccountAsync(CancellationToken cancellationToken)
    {
        if (!(await settings.GetAsync(cancellationToken)).GitHub.UseCliSignIn || await cli.ReadAsync(cancellationToken) is not { } token)
        {
            return null;
        }

        try
        {
            return new SignedInAccount(token, await auth.GetLoginAsync(token, cancellationToken), GitHubTokenSource.Cli);
        }
        catch (GitHubUnauthorizedException)
        {
            LogCliTokenRefused(logger);
            return null;
        }
    }

    /// <summary>
    /// A refresh token works once, so a request that is aborted meanwhile does not stop the renewal: the new tokens would
    /// be lost.
    /// </summary>
    /// <returns>A credential that works now, or <see langword="null"/> when it expired for good.</returns>
    private async Task<GitHubCredential?> RenewLockedAsync(GitHubCredential credential)
    {
        var now = time.GetUtcNow();
        if (!credential.NeedsRenewal(now))
        {
            return credential;
        }

        if (!credential.CanRenew(now) || options.Value.ClientId is not { } clientId)
        {
            return null;
        }

        var renewed = await auth.RenewAsync(clientId, credential.RefreshToken!, lifetime.ApplicationStopping);
        if (renewed is not null)
        {
            await SaveLockedAsync(renewed, CancellationToken.None);
        }

        return renewed;
    }

    private async Task<GitHubCredential?> LoadLockedAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await store.ReadAsync(cancellationToken) is { } text ? GitHubCredential.Deserialize(text) : null;
        }
        catch (TokenStoreUnavailableException e)
        {
            LogStoreUnreadable(logger, e);
            _storeProblem = e.Message;
            return null;
        }
    }

    private async Task SaveLockedAsync(GitHubCredential credential, CancellationToken cancellationToken)
    {
        _credential = credential;
        _loaded = true;
        try
        {
            await store.WriteAsync(credential.Serialize(), cancellationToken);
            _storeProblem = null;
        }
        catch (TokenStoreUnavailableException e)
        {
            LogStoreUnwritable(logger, e);
            _storeProblem = e.Message;
        }
    }

    private async Task PollAsync(string clientId, DeviceAuthorization authorization, GitHubSignInProgress waiting, CancellationToken cancellationToken)
    {
        var interval = authorization.Interval;
        try
        {
            while (true)
            {
                await Task.Delay(interval, time, cancellationToken);
                if (time.GetUtcNow() >= waiting.ExpiresAt)
                {
                    Finish(waiting, GitHubSignInState.Expired, "The code expired before it was entered.");
                    return;
                }

                DeviceTokenPoll poll;
                try
                {
                    poll = await auth.PollAsync(clientId, authorization.DeviceCode, cancellationToken);
                }
                catch (GitHubUnreachableException e)
                {
                    LogPollFailed(logger, e);
                    continue;
                }

                if (poll.Credential is { } credential)
                {
                    await CompleteAsync(credential, cancellationToken);
                    Finish(waiting, GitHubSignInState.SignedIn, problem: null);
                    return;
                }

                switch (poll.Error)
                {
                    case "authorization_pending":
                        break;
                    case "slow_down":
                        interval = poll.Interval ?? interval + TimeSpan.FromSeconds(5);
                        break;
                    case "expired_token":
                        Finish(waiting, GitHubSignInState.Expired, "The code expired before it was entered.");
                        return;
                    case "access_denied":
                        Finish(waiting, GitHubSignInState.Denied, "The sign-in was declined on GitHub.");
                        return;
                    default:
                        Finish(waiting, GitHubSignInState.Failed, $"GitHub refused the sign-in ({poll.Error ?? "no token returned"}).");
                        return;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task CompleteAsync(GitHubCredential credential, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await SaveLockedAsync(credential, cancellationToken);
            Invalidate();
        }
        finally
        {
            _gate.Release();
        }
    }

    private void Finish(GitHubSignInProgress waiting, GitHubSignInState state, string? problem)
    {
        lock (_signInLock)
        {
            if (ReferenceEquals(_signIn, waiting))
            {
                _signIn = waiting with { State = state, Problem = problem };
            }
        }
    }

    private void Invalidate()
    {
        _resolved = false;
        _account = null;
    }

    private static void Cancel(CancellationTokenSource? cancellation)
    {
        if (cancellation is null)
        {
            return;
        }

        cancellation.Cancel();
        cancellation.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "GitHub refused Burl's sign-in; it is forgotten")]
    private static partial void LogOwnSignInRefused(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "GitHub refused the token of the GitHub CLI")]
    private static partial void LogCliTokenRefused(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The GitHub sign-in could not be read from the credential store")]
    private static partial void LogStoreUnreadable(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The GitHub sign-in is kept for this run only")]
    private static partial void LogStoreUnwritable(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Waiting for the GitHub sign-in failed; trying again")]
    private static partial void LogPollFailed(ILogger logger, Exception exception);

    private sealed record SignedInAccount(string Token, string Login, GitHubTokenSource Source);
}
