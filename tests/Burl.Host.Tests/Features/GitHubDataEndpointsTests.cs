using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Burl.Host.Features.GitHub;
using Burl.Host.Features.Repositories;
using Burl.Host.GitHub;
using Burl.Host.Tests.GitHub;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Burl.Host.Tests.Features;

public sealed class GitHubDataEndpointsTests : IAsyncLifetime
{
    private const string Token = "gho_cli";

    private readonly TestRepository _repository = TestRepository.Create();
    private readonly FakeGitHub _gitHub = new(TimeProvider.System);
    private readonly FakeCliToken _cli = new() { Token = Token };
    private TestBurlHost _host = null!;
    private HttpClient _client = null!;
    private string _head = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Initial");
        _head = _repository.Git("rev-parse", "HEAD").Trim();
        _gitHub.Users[Token] = "alice-example";
        _host = await TestBurlHost.StartAsync(services: services =>
        {
            services.AddSingleton<ITokenStore>(new MemoryTokenStore());
            services.AddSingleton<IGitHubCliToken>(_cli);
            services.AddHttpClient(GitHubAuthClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _gitHub);
        });
        _client = _host.CreateAuthenticatedClient();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _host.DisposeAsync();
        _gitHub.Dispose();
        _repository.Dispose();
    }

    [Fact]
    public async Task The_checks_of_commits_come_from_the_repository_of_origin()
    {
        Assert.SkipUnless(_head.Length == 40, "GitHub has no SHA-256 repositories.");
        _repository.Git("remote", "add", "origin", "https://github.com/example-org/app.git");
        _gitHub.GraphQl = _ => FakeGitHub.Json("""
            {"data":{"repository":{"c0":{"statusCheckRollup":{"state":"SUCCESS","contexts":{"checkRunCountsByState":[{"state":"SUCCESS","count":1}],"nodes":[
              {"__typename":"CheckRun","status":"COMPLETED","conclusion":"SUCCESS","detailsUrl":"https://github.com/example-org/app/runs/1","checkSuite":{"workflowRun":{"url":"https://github.com/example-org/app/actions/runs/10"}}}
            ]}}}}}}
            """);
        var repoId = await OpenAsync();

        using var response = await _client.PostAsJsonAsync($"/api/repos/{repoId}/github/checks", new CommitChecksRequest([_head]), Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var checks = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        var commit = checks.GetProperty("commits").EnumerateArray().ShouldHaveSingleItem();
        commit.GetProperty("commit").GetString().ShouldBe(_head);
        commit.GetProperty("state").GetString().ShouldBe("Success");
        commit.GetProperty("url").GetString().ShouldBe("https://github.com/example-org/app/actions/runs/10");
        var variables = JsonSerializer.Deserialize<JsonElement>(_gitHub.To(GitHubGraphQlClient.Endpoint).ShouldHaveSingleItem().Body).GetProperty("variables");
        variables.GetProperty("owner").GetString().ShouldBe("example-org");
        variables.GetProperty("name").GetString().ShouldBe("app");
    }

    [Fact]
    public async Task An_issue_is_read()
    {
        _repository.Git("remote", "add", "origin", "git@github.com:example-org/app.git");
        _gitHub.GraphQl = _ => FakeGitHub.Json("""{"data":{"repository":{"issueOrPullRequest":{"__typename":"Issue","title":"Crash on start","state":"OPEN","url":"https://github.com/example-org/app/issues/12"}}}}""");
        var repoId = await OpenAsync();

        var issue = await _client.GetFromJsonAsync<JsonElement>($"/api/repos/{repoId}/github/issues/12", Ct);

        issue.GetProperty("title").GetString().ShouldBe("Crash on start");
        issue.GetProperty("state").GetString().ShouldBe("Open");
    }

    [Fact]
    public async Task A_repository_without_a_remote_on_github_has_no_github_data()
    {
        var repoId = await OpenAsync();

        using var response = await _client.GetAsync($"/api/repos/{repoId}/github/issues/12", Ct);

        await ShouldBeProblemAsync(response, HttpStatusCode.NotFound, "no-github-repository");
    }

    [Fact]
    public async Task Without_a_sign_in_github_data_needs_one()
    {
        Assert.SkipUnless(_head.Length == 40, "GitHub has no SHA-256 repositories.");
        _repository.Git("remote", "add", "origin", "https://github.com/example-org/app.git");
        _cli.Token = null;
        var repoId = await OpenAsync();

        using var response = await _client.PostAsJsonAsync($"/api/repos/{repoId}/github/checks", new CommitChecksRequest([_head]), Ct);

        await ShouldBeProblemAsync(response, HttpStatusCode.Conflict, "github-not-signed-in");
    }

    [Fact]
    public async Task A_used_up_rate_limit_says_until_when()
    {
        _repository.Git("remote", "add", "origin", "https://github.com/example-org/app.git");
        var reset = DateTimeOffset.UtcNow.AddMinutes(10);
        _gitHub.GraphQl = _ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Forbidden);
            response.Headers.Add("x-ratelimit-remaining", "0");
            response.Headers.Add("x-ratelimit-reset", reset.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
            return response;
        };
        var repoId = await OpenAsync();

        using var response = await _client.GetAsync($"/api/repos/{repoId}/github/issues/12", Ct);

        var problem = await ShouldBeProblemAsync(response, HttpStatusCode.TooManyRequests, "github-rate-limited");
        problem.GetProperty("until").GetDateTimeOffset().ShouldBe(DateTimeOffset.FromUnixTimeSeconds(reset.ToUnixTimeSeconds()));
    }

    [Fact]
    public async Task Invalid_commit_ids_are_a_bad_request()
    {
        _repository.Git("remote", "add", "origin", "https://github.com/example-org/app.git");
        var repoId = await OpenAsync();

        using var response = await _client.PostAsJsonAsync($"/api/repos/{repoId}/github/checks", new CommitChecksRequest(["HEAD"]), Ct);

        await ShouldBeProblemAsync(response, HttpStatusCode.BadRequest, "invalid-argument");
    }

    [Fact]
    public async Task Pull_requests_say_whether_their_commits_are_here_to_compare()
    {
        Assert.SkipUnless(_head.Length == 40, "GitHub has no SHA-256 repositories.");
        _repository.Git("remote", "add", "origin", "https://github.com/example-org/app.git");
        _repository.WriteFile("a.txt", "b\n");
        _repository.Commit("Second");
        var second = _repository.Git("rev-parse", "HEAD").Trim();
        const string Missing = "9999999999999999999999999999999999999999";
        _gitHub.GraphQl = _ => FakeGitHub.Json(GitHubAnswers.PullRequests(
            GitHubAnswers.PullRequest(7, "OPEN", second, _head),
            GitHubAnswers.PullRequest(8, "OPEN", Missing, _head)));
        var repoId = await OpenAsync();

        var list = await _client.GetFromJsonAsync<JsonElement>($"/api/repos/{repoId}/github/pull-requests", Ct);

        var pullRequests = list.GetProperty("pullRequests").EnumerateArray().ToList();
        pullRequests.Select(pullRequest => pullRequest.GetProperty("number").GetInt32()).ShouldBe([7, 8]);
        pullRequests[0].GetProperty("comparable").GetBoolean().ShouldBeTrue();
        pullRequests[1].GetProperty("comparable").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task The_pull_request_of_a_branch_is_found_by_its_name()
    {
        _repository.Git("remote", "add", "origin", "https://github.com/example-org/app.git");
        _gitHub.GraphQl = _ => FakeGitHub.Json(GitHubAnswers.PullRequests(GitHubAnswers.PullRequest(7, "OPEN", _head, _head)));
        var repoId = await OpenAsync();

        var found = await _client.GetFromJsonAsync<JsonElement>($"/api/repos/{repoId}/github/branch-pull-request?branch=topic-7", Ct);
        using var noBranch = await _client.GetAsync($"/api/repos/{repoId}/github/branch-pull-request?branch=", Ct);

        found.GetProperty("pullRequest").GetProperty("number").GetInt32().ShouldBe(7);
        JsonSerializer.Deserialize<JsonElement>(_gitHub.To(GitHubGraphQlClient.Endpoint).ShouldHaveSingleItem().Body)
            .GetProperty("variables").GetProperty("branch").GetString().ShouldBe("topic-7");
        noBranch.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    private async Task<string> OpenAsync()
    {
        using var response = await _client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(_repository.Path), Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<RepositoryInfo>(Ct))!.Id;
    }

    private static async Task<JsonElement> ShouldBeProblemAsync(HttpResponseMessage response, HttpStatusCode status, string type)
    {
        response.StatusCode.ShouldBe(status);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        problem.GetProperty("type").GetString().ShouldEndWith("/" + type);
        return problem;
    }
}
