using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Burl.Host.GitHub;
using Burl.Host.Tests.GitHub;
using Burl.Host.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Burl.Host.Tests.Features;

public sealed class GitHubAccountEndpointsTests : IAsyncDisposable
{
    private readonly FakeGitHub _gitHub = new(TimeProvider.System);
    private readonly FakeCliToken _cli = new();
    private TestBurlHost? _host;
    private HttpClient? _client;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        _gitHub.Dispose();
    }

    [Fact]
    public async Task The_account_of_the_cli_sign_in_is_reported_without_its_token()
    {
        _cli.Token = "gho_cli";
        _gitHub.Users["gho_cli"] = "alice-example";
        var client = await StartAsync();

        using var response = await client.GetAsync("/api/github/account", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync(Ct);
        body.ShouldNotContain("gho_cli");
        var status = JsonSerializer.Deserialize<JsonElement>(body);
        status.GetProperty("login").GetString().ShouldBe("alice-example");
        status.GetProperty("source").GetString().ShouldBe("Cli");
        status.GetProperty("canSignIn").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task A_sign_in_returns_the_code_to_enter_and_reports_its_progress()
    {
        var client = await StartAsync();

        using var started = await client.PostAsync("/api/github/sign-in", content: null, Ct);
        var progress = await client.GetFromJsonAsync<JsonElement>("/api/github/sign-in", Ct);

        started.StatusCode.ShouldBe(HttpStatusCode.OK);
        var code = await started.Content.ReadFromJsonAsync<JsonElement>(Ct);
        code.GetProperty("userCode").GetString().ShouldBe(FakeGitHub.UserCode);
        code.GetProperty("verificationUri").GetString().ShouldBe("https://github.com/login/device");
        code.GetProperty("state").GetString().ShouldBe("Waiting");
        progress.GetProperty("state").GetString().ShouldBe("Waiting");
        code.ToString().ShouldNotContain(FakeGitHub.DeviceCode);

        using var cancelled = await client.DeleteAsync("/api/github/sign-in", Ct);
        cancelled.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.GetFromJsonAsync<JsonElement>("/api/github/sign-in", Ct)).GetProperty("state").GetString().ShouldBe("Cancelled");
    }

    [Fact]
    public async Task Without_a_github_app_signing_in_is_refused()
    {
        var client = await StartAsync(clientId: null);

        using var response = await client.PostAsync("/api/github/sign-in", content: null, Ct);

        await ShouldBeProblemAsync(response, HttpStatusCode.Conflict, "github-sign-in-unavailable");
    }

    [Fact]
    public async Task No_sign_in_started_is_not_found()
    {
        var client = await StartAsync();

        using var response = await client.GetAsync("/api/github/sign-in", Ct);

        await ShouldBeProblemAsync(response, HttpStatusCode.NotFound, "no-github-sign-in");
    }

    [Fact]
    public async Task An_unreachable_github_is_a_bad_gateway()
    {
        _cli.Token = "gho_cli";
        _gitHub.Offline = true;
        var client = await StartAsync();

        using var account = await client.GetAsync("/api/github/account", Ct);
        using var signIn = await client.PostAsync("/api/github/sign-in", content: null, Ct);

        await ShouldBeProblemAsync(account, HttpStatusCode.BadGateway, "github-unreachable");
        await ShouldBeProblemAsync(signIn, HttpStatusCode.BadGateway, "github-unreachable");
    }

    [Fact]
    public async Task Signing_out_stops_using_the_cli_until_it_is_turned_back_on()
    {
        _cli.Token = "gho_cli";
        _gitHub.Users["gho_cli"] = "alice-example";
        var client = await StartAsync();

        using var signedOut = await client.DeleteAsync("/api/github/account", Ct);
        var afterSignOut = await client.GetFromJsonAsync<JsonElement>("/api/github/account", Ct);
        using var cliAgain = await client.PutAsync("/api/github/account/cli-sign-in", content: null, Ct);
        var afterCli = await client.GetFromJsonAsync<JsonElement>("/api/github/account", Ct);

        signedOut.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        afterSignOut.GetProperty("login").ValueKind.ShouldBe(JsonValueKind.Null);
        afterSignOut.GetProperty("usesCliSignIn").GetBoolean().ShouldBeFalse();
        cliAgain.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        afterCli.GetProperty("login").GetString().ShouldBe("alice-example");
    }

    [Fact]
    public async Task A_credential_store_that_cannot_delete_is_reported()
    {
        var client = await StartAsync(store: new FailingTokenStore());

        using var response = await client.DeleteAsync("/api/github/account", Ct);

        await ShouldBeProblemAsync(response, HttpStatusCode.ServiceUnavailable, "credential-store-unavailable");
    }

    private async Task<HttpClient> StartAsync(string? clientId = "Iv23liExample01", ITokenStore? store = null)
    {
        var configuration = new Dictionary<string, string?>();
        if (clientId is not null)
        {
            configuration["Burl:GitHub:ClientId"] = clientId;
        }

        _host = await TestBurlHost.StartAsync(configuration, services: services =>
        {
            services.AddSingleton(store ?? new MemoryTokenStore());
            services.AddSingleton<IGitHubCliToken>(_cli);
            services.AddHttpClient(GitHubAuthClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _gitHub);
        });
        _client = _host.CreateAuthenticatedClient();
        return _client;
    }

    private static async Task ShouldBeProblemAsync(HttpResponseMessage response, HttpStatusCode status, string type)
    {
        response.StatusCode.ShouldBe(status);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        problem.GetProperty("type").GetString().ShouldEndWith("/" + type);
    }
}
