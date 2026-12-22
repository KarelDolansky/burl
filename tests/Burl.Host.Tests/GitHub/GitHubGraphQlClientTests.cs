using System.Net;
using System.Text.Json;
using Burl.Host.GitHub;
using Microsoft.Extensions.Time.Testing;

namespace Burl.Host.Tests.GitHub;

public sealed class GitHubGraphQlClientTests : IDisposable
{
    private const string Token = "ghu_token";

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 3, 2, 9, 0, 0, TimeSpan.Zero));
    private readonly FakeGitHub _gitHub;
    private readonly GitHubGraphQlClient _client;

    public GitHubGraphQlClientTests()
    {
        _gitHub = new FakeGitHub(_time);
        _gitHub.Users[Token] = "alice-example";
        _client = new GitHubGraphQlClient(new FakeHttpClientFactory(_gitHub), _time);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _gitHub.Dispose();

    [Fact]
    public async Task The_query_and_its_variables_are_sent_with_the_token()
    {
        _gitHub.GraphQl = _ => FakeGitHub.Json("""{"data":{"viewer":{"login":"alice-example"}}}""");

        var data = await QueryAsync();

        data.GetProperty("viewer").GetProperty("login").GetString().ShouldBe("alice-example");
        var request = _gitHub.To(GitHubGraphQlClient.Endpoint).ShouldHaveSingleItem();
        request.Headers["Authorization"].ShouldBe($"Bearer {Token}");
        request.Headers["User-Agent"].ShouldBe("Burl");
        var body = JsonSerializer.Deserialize<JsonElement>(request.Body);
        body.GetProperty("query").GetString().ShouldBe("query($owner: String!) { viewer { login } }");
        body.GetProperty("variables").GetProperty("owner").GetString().ShouldBe("example-org");
    }

    [Fact]
    public async Task A_refused_token_is_reported()
    {
        await Should.ThrowAsync<GitHubUnauthorizedException>(() => _client.QueryAsync("ghu_revoked", "query { viewer { login } }", new Dictionary<string, object>(), Ct));
    }

    [Fact]
    public async Task Partial_data_comes_back_with_the_parts_github_could_not_resolve_as_null()
    {
        _gitHub.GraphQl = _ => FakeGitHub.Json("""{"data":{"repository":null},"errors":[{"type":"NOT_FOUND","message":"Could not resolve to a Repository."}]}""");

        var data = await QueryAsync();

        data.GetProperty("repository").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Fact]
    public async Task Errors_without_data_fail_with_the_first_message()
    {
        _gitHub.GraphQl = _ => FakeGitHub.Json("""{"errors":[{"message":"Field 'nope' doesn't exist on type 'Query'"}]}""");

        var failure = await Should.ThrowAsync<GitHubQueryException>(QueryAsync);

        failure.Message.ShouldBe("Field 'nope' doesn't exist on type 'Query'");
    }

    [Fact]
    public async Task A_used_up_limit_stops_queries_until_the_reset()
    {
        var reset = _time.GetUtcNow().AddMinutes(10);
        _gitHub.GraphQl = _ => WithLimit(FakeGitHub.Json("""{"data":{}}"""), remaining: 0, reset);
        await QueryAsync();

        var failure = await Should.ThrowAsync<GitHubRateLimitedException>(QueryAsync);

        failure.Until.ShouldBe(reset);
        _gitHub.To(GitHubGraphQlClient.Endpoint).Count.ShouldBe(1);
        _time.Advance(TimeSpan.FromMinutes(10));
        _gitHub.GraphQl = _ => FakeGitHub.Json("""{"data":{}}""");
        await QueryAsync();
        _gitHub.To(GitHubGraphQlClient.Endpoint).Count.ShouldBe(2);
    }

    [Fact]
    public async Task A_rate_limited_answer_stops_queries_until_the_reset()
    {
        var reset = _time.GetUtcNow().AddMinutes(5);
        _gitHub.GraphQl = _ => WithLimit(new HttpResponseMessage(HttpStatusCode.Forbidden), remaining: 0, reset);

        (await Should.ThrowAsync<GitHubRateLimitedException>(QueryAsync)).Until.ShouldBe(reset);
        (await Should.ThrowAsync<GitHubRateLimitedException>(QueryAsync)).Until.ShouldBe(reset);
        _gitHub.To(GitHubGraphQlClient.Endpoint).Count.ShouldBe(1);
    }

    [Fact]
    public async Task Retry_after_is_respected()
    {
        _gitHub.GraphQl = _ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(60));
            return response;
        };

        (await Should.ThrowAsync<GitHubRateLimitedException>(QueryAsync)).Until.ShouldBe(_time.GetUtcNow().AddSeconds(60));
    }

    [Fact]
    public async Task A_rate_limited_error_in_the_answer_stops_queries()
    {
        var reset = _time.GetUtcNow().AddMinutes(3);
        _gitHub.GraphQl = _ => WithLimit(FakeGitHub.Json("""{"errors":[{"type":"RATE_LIMITED","message":"API rate limit exceeded"}]}"""), remaining: 0, reset);

        (await Should.ThrowAsync<GitHubRateLimitedException>(QueryAsync)).Until.ShouldBe(reset);
    }

    [Fact]
    public async Task Other_refusals_are_failures_without_a_wait()
    {
        _gitHub.GraphQl = _ => new HttpResponseMessage(HttpStatusCode.Forbidden);

        await Should.ThrowAsync<GitHubUnreachableException>(QueryAsync);
        await Should.ThrowAsync<GitHubUnreachableException>(QueryAsync);
        _gitHub.To(GitHubGraphQlClient.Endpoint).Count.ShouldBe(2);
    }

    [Fact]
    public async Task An_unreachable_github_is_reported()
    {
        _gitHub.Offline = true;

        await Should.ThrowAsync<GitHubUnreachableException>(QueryAsync);
    }

    private Task<JsonElement> QueryAsync() =>
        _client.QueryAsync(Token, "query($owner: String!) { viewer { login } }", new Dictionary<string, object> { ["owner"] = "example-org" }, Ct);

    private static HttpResponseMessage WithLimit(HttpResponseMessage response, int remaining, DateTimeOffset reset)
    {
        response.Headers.Add("x-ratelimit-remaining", remaining.ToString(System.Globalization.CultureInfo.InvariantCulture));
        response.Headers.Add("x-ratelimit-reset", reset.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
        return response;
    }
}
