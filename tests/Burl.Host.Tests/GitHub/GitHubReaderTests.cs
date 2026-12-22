using System.Net;
using System.Text.Json;
using Burl.Core.GitHub;
using Burl.Host.GitHub;
using Microsoft.Extensions.Time.Testing;

namespace Burl.Host.Tests.GitHub;

public sealed class GitHubReaderTests : IDisposable
{
    private const string Token = "gho_cli";
    private const string First = "1111111111111111111111111111111111111111";
    private const string Second = "2222222222222222222222222222222222222222";
    private const string Third = "3333333333333333333333333333333333333333";

    private static readonly GitHubRepository Repository = new("origin", "example-org", "app");

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 3, 2, 9, 0, 0, TimeSpan.Zero));
    private readonly FakeGitHub _gitHub;
    private readonly FakeCliToken _cli = new() { Token = Token };
    private readonly GitHubTestAccount _account;
    private readonly GitHubReader _reader;

    public GitHubReaderTests()
    {
        _gitHub = new FakeGitHub(_time);
        _gitHub.Users[Token] = "alice-example";
        _account = new GitHubTestAccount(_gitHub, _time, new MemoryTokenStore(), _cli);
        _reader = new GitHubReader(new GitHubGraphQlClient(new FakeHttpClientFactory(_gitHub), _time), _account.Account);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _account.Dispose();
        _gitHub.Dispose();
    }

    [Fact]
    public async Task The_checks_of_each_commit_are_counted_and_link_to_the_run_to_look_at()
    {
        _gitHub.GraphQl = _ => FakeGitHub.Json("""
            {"data":{"repository":{
              "c0":{"statusCheckRollup":{"state":"FAILURE","contexts":{"nodes":[
                {"__typename":"CheckRun","status":"COMPLETED","conclusion":"SUCCESS","detailsUrl":"https://github.com/example-org/app/runs/1","checkSuite":{"workflowRun":{"url":"https://github.com/example-org/app/actions/runs/10"}}},
                {"__typename":"CheckRun","status":"COMPLETED","conclusion":"FAILURE","detailsUrl":"https://github.com/example-org/app/runs/2","checkSuite":{"workflowRun":{"url":"https://github.com/example-org/app/actions/runs/20"}}},
                {"__typename":"StatusContext","state":"SUCCESS","targetUrl":"https://ci.example/build/7"}
              ]}}},
              "c1":{"statusCheckRollup":{"state":"PENDING","contexts":{"nodes":[
                {"__typename":"CheckRun","status":"IN_PROGRESS","conclusion":null,"detailsUrl":"https://github.com/example-org/app/runs/3","checkSuite":{"workflowRun":null}},
                {"__typename":"CheckRun","status":"COMPLETED","conclusion":"SKIPPED","detailsUrl":"https://github.com/example-org/app/runs/4","checkSuite":{"workflowRun":null}}
              ]}}},
              "c2":{"statusCheckRollup":null}
            }}}
            """);

        var checks = await _reader.GetChecksAsync(Repository, [First, Second, Third], Ct);

        checks.ShouldBe([
            new CommitChecks(First, CheckState.Failure, Passed: 2, Failed: 1, Pending: 0, new Uri("https://github.com/example-org/app/actions/runs/20")),
            new CommitChecks(Second, CheckState.Pending, Passed: 1, Failed: 0, Pending: 1, new Uri("https://github.com/example-org/app/runs/3")),
        ]);
    }

    [Fact]
    public async Task The_commits_go_as_variables_of_one_query()
    {
        _gitHub.GraphQl = _ => FakeGitHub.Json("""{"data":{"repository":{"c0":null,"c1":null}}}""");

        await _reader.GetChecksAsync(Repository, [First, Second], Ct);

        var body = JsonSerializer.Deserialize<JsonElement>(_gitHub.To(GitHubGraphQlClient.Endpoint).ShouldHaveSingleItem().Body);
        var variables = body.GetProperty("variables");
        variables.GetProperty("owner").GetString().ShouldBe("example-org");
        variables.GetProperty("name").GetString().ShouldBe("app");
        variables.GetProperty("c0").GetString().ShouldBe(First);
        variables.GetProperty("c1").GetString().ShouldBe(Second);
        body.GetProperty("query").GetString()!.ShouldNotContain(First);
    }

    [Fact]
    public async Task Checks_only_outside_github_link_to_the_checks_page_of_the_commit()
    {
        _gitHub.GraphQl = _ => FakeGitHub.Json("""
            {"data":{"repository":{"c0":{"statusCheckRollup":{"state":"SUCCESS","contexts":{"nodes":[
              {"__typename":"StatusContext","state":"SUCCESS","targetUrl":"https://ci.example/build/7"}
            ]}}}}}}
            """);

        var checks = await _reader.GetChecksAsync(Repository, [First], Ct);

        checks.ShouldHaveSingleItem().Url.ShouldBe(new Uri($"https://github.com/example-org/app/commit/{First}/checks"));
    }

    [Theory]
    [InlineData("HEAD")]
    [InlineData("111111")]
    [InlineData("1111111111111111111111111111111111111111\") { x }")]
    public async Task Only_full_commit_ids_are_asked_about(string commit)
    {
        await Should.ThrowAsync<ArgumentException>(() => _reader.GetChecksAsync(Repository, [commit], Ct));
        _gitHub.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task Too_many_commits_at_once_are_refused()
    {
        var commits = Enumerable.Range(0, GitHubReader.MaxCommits + 1).Select(index => index.ToString("x40", System.Globalization.CultureInfo.InvariantCulture)).ToList();

        await Should.ThrowAsync<ArgumentException>(() => _reader.GetChecksAsync(Repository, commits, Ct));
    }

    [Fact]
    public async Task A_repository_the_account_cannot_see_is_reported()
    {
        _gitHub.GraphQl = _ => FakeGitHub.Json("""{"data":{"repository":null},"errors":[{"type":"NOT_FOUND","message":"Could not resolve to a Repository with the name 'example-org/app'."}]}""");

        await Should.ThrowAsync<GitHubRepositoryNotAccessibleException>(() => _reader.GetChecksAsync(Repository, [First], Ct));
    }

    [Fact]
    public async Task Without_a_sign_in_nothing_is_sent()
    {
        _cli.Token = null;

        await Should.ThrowAsync<GitHubNotSignedInException>(() => _reader.GetChecksAsync(Repository, [First], Ct));
        _gitHub.To(GitHubGraphQlClient.Endpoint).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_token_refused_on_the_way_makes_the_account_look_again()
    {
        (await _account.Account.GetTokenAsync(Ct)).ShouldBe(Token);
        _cli.Token = "gho_new";
        _gitHub.Users["gho_new"] = "alice-example";
        _gitHub.GraphQl = _ => new HttpResponseMessage(HttpStatusCode.Unauthorized);

        await Should.ThrowAsync<GitHubNotSignedInException>(() => _reader.GetChecksAsync(Repository, [First], Ct));

        (await _account.Account.GetTokenAsync(Ct)).ShouldBe("gho_new");
    }

    [Fact]
    public async Task An_issue_has_its_title_and_state()
    {
        _gitHub.GraphQl = _ => FakeGitHub.Json("""{"data":{"repository":{"issueOrPullRequest":{"__typename":"Issue","title":"Crash on start","state":"CLOSED","url":"https://github.com/example-org/app/issues/12"}}}}""");

        var issue = await _reader.GetIssueAsync(Repository, 12, Ct);

        issue.ShouldBe(new GitHubIssue(12, "Crash on start", GitHubIssueState.Closed, IsPullRequest: false, IsDraft: false, new Uri("https://github.com/example-org/app/issues/12")));
        var body = JsonSerializer.Deserialize<JsonElement>(_gitHub.To(GitHubGraphQlClient.Endpoint).ShouldHaveSingleItem().Body);
        body.GetProperty("variables").GetProperty("number").GetInt32().ShouldBe(12);
    }

    [Fact]
    public async Task A_pull_request_is_an_issue_too()
    {
        _gitHub.GraphQl = _ => FakeGitHub.Json("""{"data":{"repository":{"issueOrPullRequest":{"__typename":"PullRequest","title":"Add search","state":"OPEN","isDraft":true,"url":"https://github.com/example-org/app/pull/13"}}}}""");

        var issue = await _reader.GetIssueAsync(Repository, 13, Ct);

        issue.ShouldBe(new GitHubIssue(13, "Add search", GitHubIssueState.Open, IsPullRequest: true, IsDraft: true, new Uri("https://github.com/example-org/app/pull/13")));
    }

    [Fact]
    public async Task A_missing_issue_is_not_found()
    {
        _gitHub.GraphQl = _ => FakeGitHub.Json("""{"data":{"repository":{"issueOrPullRequest":null}},"errors":[{"type":"NOT_FOUND","message":"Could not resolve to an issue or pull request with the number of 99."}]}""");

        await Should.ThrowAsync<GitHubIssueNotFoundException>(() => _reader.GetIssueAsync(Repository, 99, Ct));
    }
}
