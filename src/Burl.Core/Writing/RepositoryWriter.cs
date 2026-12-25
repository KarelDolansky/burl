using System.Collections.Concurrent;
using Burl.Core.Git;
using Burl.Core.Repositories;
using Burl.Core.Trust;
using Microsoft.Extensions.Options;

namespace Burl.Core.Writing;

/// <summary>
/// Runs operations that change a repository: one at a time per repository (all worktrees share refs), and only when
/// the repository, as it is at that moment, allows writes (<see cref="TrustAssessment.AllowsWrites"/>). Hooks added or
/// trust revoked since the repository was opened are seen before the next write.
/// </summary>
public sealed class RepositoryWriter(RepositoryTrust trust, IOptions<GitOptions> options)
{
    private readonly ConcurrentDictionary<string, RepositoryGate> _gates = new(StringComparer.Ordinal);

    /// <summary>
    /// Runs a local write. It is cancellable only until it starts: git stopped in the middle would leave its lock file
    /// and half of its changes behind, so <paramref name="write"/> gets a token that is never cancelled.
    /// </summary>
    /// <exception cref="WritesNotAllowedException">The repository defines programs and is not trusted.</exception>
    /// <exception cref="RemoteRepositoryReadOnlyException">The repository was opened over SSH.</exception>
    /// <exception cref="GitRefusedException">A git command failed and <paramref name="write"/> did not explain it better.</exception>
    /// <exception cref="FilesNotWrittenException">git could not replace or delete files; the change is made, or it stopped part way.</exception>
    /// <exception cref="ChangesPutAsideException">git failed after it had put the local changes aside; they are in a stash.</exception>
    public Task<T> RunAsync<T>(
        RepositoryContext repository,
        Func<WriteSession, CancellationToken, Task<T>> write,
        CancellationToken cancellationToken) =>
        RunCoreAsync(repository, write, cancellationToken, CancellationToken.None);

    /// <inheritdoc cref="RunAsync{T}"/>
    public Task RunAsync(RepositoryContext repository, Func<WriteSession, CancellationToken, Task> write, CancellationToken cancellationToken) =>
        RunAsync(repository, WithoutResult(write), cancellationToken);

    /// <summary>Runs a write that waits for another machine (a fetch, pull or push) and stays cancellable all the time.</summary>
    /// <inheritdoc cref="RunAsync{T}"/>
    public async Task<T> RunNetworkAsync<T>(
        RepositoryContext repository,
        Func<WriteSession, CancellationToken, Task<T>> write,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var gate = GateOf(repository);
        await gate.EnterNetworkAsync(cancellationToken);
        try
        {
            return await RunCoreAsync(repository, write, cancellationToken, cancellationToken);
        }
        finally
        {
            gate.LeaveNetwork();
        }
    }

    /// <inheritdoc cref="RunNetworkAsync{T}"/>
    public Task RunNetworkAsync(RepositoryContext repository, Func<WriteSession, CancellationToken, Task> write, CancellationToken cancellationToken) =>
        RunNetworkAsync(repository, WithoutResult(write), cancellationToken);

    /// <summary>
    /// Runs a fetch nobody waits for. It gives way to the user's own fetch, pull and push: it does not start while one
    /// runs, and it is cancelled when one starts. Local writes run beside it, so a slow remote never holds up a commit;
    /// <paramref name="write"/> must therefore change nothing but refs of remotes, which git locks itself.
    /// </summary>
    /// <returns>Whether it ran to its end.</returns>
    /// <inheritdoc cref="RunAsync{T}"/>
    public async Task<bool> RunInBackgroundAsync(
        RepositoryContext repository,
        Func<WriteSession, CancellationToken, Task> write,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(write);
        RemoteRepositoryReadOnlyException.ThrowIfRemote(repository);

        var gate = GateOf(repository);
        if (gate.TryStartBackground(cancellationToken) is not { } run)
        {
            return false;
        }

        try
        {
            await EnsureWritesAllowedAsync(repository, run.Token);
            await write(new WriteSession(repository, trust.BaseRunner, options.Value.IndexLockWait), run.Token);
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && run.Token.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            await gate.EndBackgroundAsync(run);
        }
    }

    /// <summary>
    /// Waits for the running writes and lets no other start in their repositories. For the end of the application, once
    /// it takes no more requests.
    /// </summary>
    public Task CompleteAsync() => Task.WhenAll(_gates.Values.Select(gate => gate.Writes.WaitAsync()));

    private async Task<T> RunCoreAsync<T>(
        RepositoryContext repository,
        Func<WriteSession, CancellationToken, Task<T>> write,
        CancellationToken untilStarted,
        CancellationToken whileRunning)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(write);
        RemoteRepositoryReadOnlyException.ThrowIfRemote(repository);

        var writes = GateOf(repository).Writes;
        await writes.WaitAsync(untilStarted);
        var session = new WriteSession(repository, trust.BaseRunner, options.Value.IndexLockWait);
        T result;
        try
        {
            await EnsureWritesAllowedAsync(repository, untilStarted);
            result = await write(session, whileRunning);
        }
        catch (Exception exception) when (session.PutAside is not null)
        {
            throw new ChangesPutAsideException(session.PutAside.Commit, session.PutAside.IsListed, exception);
        }
        catch (Exception exception) when (session.NotWritten is not null && exception is GitCommandFailedException or GitRefusedException)
        {
            throw FilesNotWrittenException.PartWay(session.NotWritten, exception);
        }
        catch (GitCommandFailedException failed)
        {
            throw new GitRefusedException(failed.StandardError.Trim(), failed);
        }
        finally
        {
            writes.Release();
        }

        return session.NotWritten is { } output ? throw FilesNotWrittenException.Done(output) : result;
    }

    private RepositoryGate GateOf(RepositoryContext repository) => _gates.GetOrAdd(repository.CommonDirectory, _ => new RepositoryGate());

    private async Task EnsureWritesAllowedAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        var assessment = await trust.AssessAsync(repository.CommandDirectory, repository.GitDirectory, repository.CommonDirectory, cancellationToken);
        if (!assessment.AllowsWrites)
        {
            throw new WritesNotAllowedException(assessment);
        }
    }

    private static Func<WriteSession, CancellationToken, Task<bool>> WithoutResult(Func<WriteSession, CancellationToken, Task> write)
    {
        ArgumentNullException.ThrowIfNull(write);
        return async (session, token) =>
        {
            await write(session, token);
            return true;
        };
    }
}
