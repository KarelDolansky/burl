using Burl.Host.Cli;
using Burl.Host.Features.Settings;
using Burl.Host.GitHub;
using Burl.Host.Hosting;
using Burl.Host.Tests.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Burl.Host.Tests.GitHub;

public sealed class GitHubAccountTests : IDisposable
{
    private const string ClientId = "Iv23liExample01";

    private readonly string _directory = Directory.CreateTempSubdirectory("burl-github-tests-").FullName;
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 3, 2, 9, 0, 0, TimeSpan.Zero));
    private readonly IHostApplicationLifetime _lifetime = Substitute.For<IHostApplicationLifetime>();
    private readonly FakeGitHub _gitHub;
    private readonly FakeCliToken _cli = new();
    private readonly SettingsStore _settings;
    private readonly List<GitHubAccount> _accounts = [];
    private ITokenStore _store = new MemoryTokenStore();

    public GitHubAccountTests()
    {
        _gitHub = new FakeGitHub(_time);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [AppPaths.StateDirectoryKey] = _directory,
                [AppPaths.ConfigDirectoryKey] = _directory,
            })
            .Build();
        _settings = new SettingsStore(AppPaths.FromConfiguration(configuration), new RecordedDamagedFiles(), new LaunchOptions(Browser: true, Port: null, SmokeTest: false), NullLogger<SettingsStore>.Instance);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        foreach (var account in _accounts)
        {
            account.Dispose();
        }

        _settings.Dispose();
        _gitHub.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task Without_any_sign_in_there_is_no_account()
    {
        var status = await Account().GetStatusAsync(Ct);

        status.Enabled.ShouldBeTrue();
        status.Login.ShouldBeNull();
        status.Source.ShouldBeNull();
        status.CanSignIn.ShouldBeTrue();
        status.UsesCliSignIn.ShouldBeTrue();
    }

    [Fact]
    public async Task The_sign_in_of_the_github_cli_is_used()
    {
        _cli.Token = "gho_cli";
        _gitHub.Users["gho_cli"] = "alice-example";
        var account = Account();

        var status = await account.GetStatusAsync(Ct);

        status.Login.ShouldBe("alice-example");
        status.Source.ShouldBe(GitHubTokenSource.Cli);
        (await account.GetTokenAsync(Ct)).ShouldBe("gho_cli");
        _cli.Reads.ShouldBe(1);
    }

    [Fact]
    public async Task A_sign_in_with_the_cli_while_burl_runs_is_found()
    {
        var account = Account();
        (await account.GetStatusAsync(Ct)).Login.ShouldBeNull();
        _cli.Token = "gho_cli";
        _gitHub.Users["gho_cli"] = "alice-example";

        (await account.GetStatusAsync(Ct)).Login.ShouldBe("alice-example");

        (await account.GetTokenAsync(Ct)).ShouldBe("gho_cli");
    }

    [Fact]
    public async Task A_refused_cli_token_means_no_account()
    {
        _cli.Token = "gho_revoked";

        (await Account().GetStatusAsync(Ct)).Login.ShouldBeNull();
    }

    [Fact]
    public async Task The_device_flow_signs_in_and_the_sign_in_is_remembered()
    {
        _gitHub.Users["ghu_new"] = "alice-example";
        _gitHub.AnswerToken(FakeGitHub.Error("authorization_pending"), FakeGitHub.Token("ghu_new"));
        var account = Account();

        var waiting = await account.StartSignInAsync(Ct);
        await FinishSignInAsync(account);

        waiting.State.ShouldBe(GitHubSignInState.Waiting);
        waiting.UserCode.ShouldBe(FakeGitHub.UserCode);
        waiting.VerificationUri.ShouldBe(new Uri("https://github.com/login/device"));
        account.SignInProgress!.State.ShouldBe(GitHubSignInState.SignedIn);
        var status = await account.GetStatusAsync(Ct);
        status.Login.ShouldBe("alice-example");
        status.Source.ShouldBe(GitHubTokenSource.Burl);
        status.RemembersSignIn.ShouldBeFalse();
        GitHubCredential.Deserialize((await _store.ReadAsync(Ct))!)!.AccessToken.ShouldBe("ghu_new");
        (await Account().GetTokenAsync(Ct)).ShouldBe("ghu_new");
    }

    [Fact]
    public async Task The_device_flow_sends_only_the_client_id_and_the_device_code()
    {
        _gitHub.AnswerToken(FakeGitHub.Token("ghu_new"));
        var account = Account();

        await account.StartSignInAsync(Ct);
        await FinishSignInAsync(account);

        _gitHub.To(GitHubAuthClient.DeviceCodeUri).ShouldHaveSingleItem().Form.ShouldBe(new Dictionary<string, string> { ["client_id"] = ClientId });
        _gitHub.To(GitHubAuthClient.AccessTokenUri).ShouldHaveSingleItem().Form.ShouldBe(new Dictionary<string, string>
        {
            ["client_id"] = ClientId,
            ["device_code"] = FakeGitHub.DeviceCode,
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
        });
        _gitHub.Requests.ShouldAllBe(request => request.Headers["User-Agent"] == "Burl");
    }

    [Fact]
    public async Task Slow_down_makes_the_wait_between_polls_longer()
    {
        _gitHub.AnswerToken(FakeGitHub.Error("slow_down", interval: 10), FakeGitHub.Token("ghu_new"));
        var account = Account();

        await account.StartSignInAsync(Ct);
        await FinishSignInAsync(account);

        var polls = _gitHub.To(GitHubAuthClient.AccessTokenUri);
        polls.Count.ShouldBe(2);
        (polls[1].At - polls[0].At).ShouldBeGreaterThanOrEqualTo(TimeSpan.FromSeconds(10));
        account.SignInProgress!.State.ShouldBe(GitHubSignInState.SignedIn);
    }

    [Fact]
    public async Task A_code_nobody_enters_expires()
    {
        _gitHub.DeviceCodeAnswer = """{"device_code":"d","user_code":"U","verification_uri":"https://github.com/login/device","expires_in":30,"interval":5}""";
        var account = Account();

        await account.StartSignInAsync(Ct);
        await FinishSignInAsync(account);

        account.SignInProgress!.State.ShouldBe(GitHubSignInState.Expired);
        (await account.GetStatusAsync(Ct)).Login.ShouldBeNull();
    }

    [Theory]
    [InlineData("access_denied", GitHubSignInState.Denied)]
    [InlineData("expired_token", GitHubSignInState.Expired)]
    [InlineData("unsupported_grant_type", GitHubSignInState.Failed)]
    public async Task A_refused_sign_in_ends_the_wait(string error, GitHubSignInState state)
    {
        _gitHub.AnswerToken(FakeGitHub.Error(error));
        var account = Account();

        await account.StartSignInAsync(Ct);
        await FinishSignInAsync(account);

        account.SignInProgress!.State.ShouldBe(state);
        account.SignInProgress.Problem.ShouldNotBeNull();
    }

    [Fact]
    public async Task The_wait_goes_on_while_github_cannot_be_reached()
    {
        _gitHub.AnswerToken(FakeGitHub.Token("ghu_new"));
        var account = Account();
        await account.StartSignInAsync(Ct);
        _gitHub.Offline = true;
        _time.Advance(TimeSpan.FromSeconds(12));
        await Task.WhenAny(account.Polling, Task.Delay(50, Ct));

        _gitHub.Offline = false;
        await FinishSignInAsync(account);

        account.SignInProgress!.State.ShouldBe(GitHubSignInState.SignedIn);
    }

    [Fact]
    public async Task A_cancelled_sign_in_stops_waiting()
    {
        var account = Account();
        await account.StartSignInAsync(Ct);

        account.CancelSignIn();
        await account.Polling;

        account.SignInProgress!.State.ShouldBe(GitHubSignInState.Cancelled);
    }

    [Fact]
    public async Task Without_a_github_app_burl_cannot_sign_in_on_its_own()
    {
        var account = Account(clientId: null);

        await Should.ThrowAsync<GitHubSignInUnavailableException>(() => account.StartSignInAsync(Ct));
        (await account.GetStatusAsync(Ct)).CanSignIn.ShouldBeFalse();
    }

    [Fact]
    public async Task Burls_own_sign_in_comes_before_the_cli()
    {
        _cli.Token = "gho_cli";
        _gitHub.Users["gho_cli"] = "alice-example";
        _gitHub.Users["ghu_own"] = "bob-example";
        await _store.WriteAsync(new GitHubCredential("ghu_own", null, null, null).Serialize(), Ct);

        var status = await Account().GetStatusAsync(Ct);

        status.Login.ShouldBe("bob-example");
        status.Source.ShouldBe(GitHubTokenSource.Burl);
        _cli.Reads.ShouldBe(0);
    }

    [Fact]
    public async Task A_revoked_own_sign_in_is_forgotten()
    {
        _cli.Token = "gho_cli";
        _gitHub.Users["gho_cli"] = "alice-example";
        await _store.WriteAsync(new GitHubCredential("ghu_revoked", null, null, null).Serialize(), Ct);

        var status = await Account().GetStatusAsync(Ct);

        status.Source.ShouldBe(GitHubTokenSource.Cli);
        (await _store.ReadAsync(Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task An_expired_token_is_renewed_with_the_refresh_token()
    {
        var now = _time.GetUtcNow();
        await _store.WriteAsync(new GitHubCredential("ghu_old", now.AddMinutes(1), "ghr_refresh", now.AddDays(30)).Serialize(), Ct);
        _gitHub.AnswerToken(FakeGitHub.Token("ghu_renewed", expiresIn: 28800, refreshToken: "ghr_next", refreshExpiresIn: 15897600));
        _gitHub.Users["ghu_renewed"] = "alice-example";

        var token = await Account().GetTokenAsync(Ct);

        token.ShouldBe("ghu_renewed");
        _gitHub.To(GitHubAuthClient.AccessTokenUri).ShouldHaveSingleItem().Form.ShouldBe(new Dictionary<string, string>
        {
            ["client_id"] = ClientId,
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = "ghr_refresh",
        });
        var stored = GitHubCredential.Deserialize((await _store.ReadAsync(Ct))!)!;
        stored.AccessToken.ShouldBe("ghu_renewed");
        stored.RefreshToken.ShouldBe("ghr_next");
        stored.ExpiresAt.ShouldBe(now.AddHours(8));
    }

    [Fact]
    public async Task A_token_renewed_while_burl_runs_is_used()
    {
        var now = _time.GetUtcNow();
        await _store.WriteAsync(new GitHubCredential("ghu_old", now.AddHours(8), "ghr_refresh", now.AddDays(30)).Serialize(), Ct);
        _gitHub.Users["ghu_old"] = "alice-example";
        _gitHub.Users["ghu_renewed"] = "alice-example";
        _gitHub.AnswerToken(FakeGitHub.Token("ghu_renewed", expiresIn: 28800, refreshToken: "ghr_next", refreshExpiresIn: 15897600));
        var account = Account();
        (await account.GetTokenAsync(Ct)).ShouldBe("ghu_old");

        _time.Advance(TimeSpan.FromHours(8));

        (await account.GetTokenAsync(Ct)).ShouldBe("ghu_renewed");
    }

    [Fact]
    public async Task A_refused_refresh_token_ends_the_sign_in()
    {
        await StoreExpiredAsync();
        _gitHub.AnswerToken(FakeGitHub.Error("bad_refresh_token"));

        (await Account().GetStatusAsync(Ct)).Login.ShouldBeNull();

        (await _store.ReadAsync(Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task Another_refusal_of_the_renewal_keeps_the_sign_in()
    {
        await StoreExpiredAsync();
        _gitHub.AnswerToken(
            FakeGitHub.Error("incorrect_client_credentials"),
            FakeGitHub.Token("ghu_renewed", expiresIn: 28800, refreshToken: "ghr_next", refreshExpiresIn: 15897600));
        _gitHub.Users["ghu_renewed"] = "alice-example";
        var account = Account();

        var refusal = await Should.ThrowAsync<GitHubUnreachableException>(() => account.GetStatusAsync(Ct));

        refusal.Message.ShouldContain("incorrect_client_credentials");
        (await account.GetStatusAsync(Ct)).Login.ShouldBe("alice-example");
    }

    [Fact]
    public async Task A_renewal_is_kept_when_the_request_that_needed_it_is_aborted()
    {
        await StoreExpiredAsync();
        _gitHub.AnswerToken(FakeGitHub.Token("ghu_renewed", expiresIn: 28800, refreshToken: "ghr_next", refreshExpiresIn: 15897600));
        _gitHub.Users["ghu_renewed"] = "alice-example";
        using var request = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _gitHub.TokenRequested = request.Cancel;

        await Should.ThrowAsync<OperationCanceledException>(() => Account().GetTokenAsync(request.Token));

        GitHubCredential.Deserialize((await _store.ReadAsync(Ct))!)!.RefreshToken.ShouldBe("ghr_next");
        (await Account().GetTokenAsync(Ct)).ShouldBe("ghu_renewed");
    }

    [Fact]
    public async Task A_sign_in_past_its_refresh_token_is_forgotten()
    {
        var now = _time.GetUtcNow();
        await _store.WriteAsync(new GitHubCredential("ghu_old", now.AddHours(-1), "ghr_refresh", now.AddMinutes(-1)).Serialize(), Ct);

        (await Account().GetStatusAsync(Ct)).Login.ShouldBeNull();

        (await _store.ReadAsync(Ct)).ShouldBeNull();
        _gitHub.To(GitHubAuthClient.AccessTokenUri).ShouldBeEmpty();
    }

    [Fact]
    public async Task Signing_out_forgets_the_sign_in_and_stops_using_the_cli()
    {
        _cli.Token = "gho_cli";
        _gitHub.Users["gho_cli"] = "alice-example";
        _gitHub.Users["ghu_own"] = "bob-example";
        await _store.WriteAsync(new GitHubCredential("ghu_own", null, null, null).Serialize(), Ct);
        var account = Account();
        (await account.GetStatusAsync(Ct)).Login.ShouldBe("bob-example");

        await account.SignOutAsync(Ct);

        var status = await account.GetStatusAsync(Ct);
        status.Login.ShouldBeNull();
        status.UsesCliSignIn.ShouldBeFalse();
        (await _store.ReadAsync(Ct)).ShouldBeNull();
        (await Account().GetStatusAsync(Ct)).Login.ShouldBeNull();
    }

    [Fact]
    public async Task The_cli_sign_in_can_be_used_again_after_signing_out()
    {
        _cli.Token = "gho_cli";
        _gitHub.Users["gho_cli"] = "alice-example";
        var account = Account();
        await account.SignOutAsync(Ct);

        await account.UseCliSignInAsync(Ct);

        (await account.GetStatusAsync(Ct)).Source.ShouldBe(GitHubTokenSource.Cli);
    }

    [Fact]
    public async Task Without_a_usable_credential_store_the_sign_in_lasts_for_this_run()
    {
        _store = new FailingTokenStore();
        _gitHub.Users["ghu_new"] = "alice-example";
        _gitHub.AnswerToken(FakeGitHub.Token("ghu_new"));
        var account = Account();

        await account.StartSignInAsync(Ct);
        await FinishSignInAsync(account);

        var status = await account.GetStatusAsync(Ct);
        status.Login.ShouldBe("alice-example");
        status.RemembersSignIn.ShouldBeFalse();
        status.StoreProblem.ShouldBe("The keyring is locked.");
    }

    [Fact]
    public async Task Turned_off_github_access_touches_nothing()
    {
        _cli.Token = "gho_cli";
        _store = new FailingTokenStore();
        var account = Account(enabled: false);

        var status = await account.GetStatusAsync(Ct);

        status.Enabled.ShouldBeFalse();
        status.Login.ShouldBeNull();
        (await account.GetTokenAsync(Ct)).ShouldBeNull();
        await Should.ThrowAsync<GitHubSignInUnavailableException>(() => account.StartSignInAsync(Ct));
        _cli.Reads.ShouldBe(0);
        _gitHub.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_unreachable_github_is_reported()
    {
        _cli.Token = "gho_cli";
        _gitHub.Offline = true;

        await Should.ThrowAsync<GitHubUnreachableException>(() => Account().GetStatusAsync(Ct));
    }

    private Task StoreExpiredAsync()
    {
        var now = _time.GetUtcNow();
        return _store.WriteAsync(new GitHubCredential("ghu_old", now.AddMinutes(1), "ghr_refresh", now.AddDays(30)).Serialize(), Ct);
    }

    private GitHubAccount Account(string? clientId = ClientId, bool enabled = true)
    {
        var account = new GitHubAccount(
            new GitHubAuthClient(new FakeHttpClientFactory(_gitHub), _time),
            _store,
            _cli,
            _settings,
            Microsoft.Extensions.Options.Options.Create(new GitHubOptions { ClientId = clientId, Enabled = enabled }),
            _time,
            _lifetime,
            NullLogger<GitHubAccount>.Instance);
        _accounts.Add(account);
        return account;
    }

    private async Task FinishSignInAsync(GitHubAccount account)
    {
        for (var step = 0; step < 1000 && !account.Polling.IsCompleted; step++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await Task.WhenAny(account.Polling, Task.Delay(5, Ct));
        }

        await account.Polling;
    }
}
