using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Burl.Core.Remotes;
using Burl.Host.Features.Remotes;
using Burl.Host.Features.Repositories;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Host.Tests.Features;

public sealed class RemoteEndpointsTests : IAsyncLifetime
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly TestRepository _other = TestRepository.Create();
    private string _upstream = string.Empty;
    private TestBurlHost _host = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _upstream = Directory.CreateTempSubdirectory("burl-upstream-").FullName;
        GitCli.Expect(_upstream, null, "init", "--quiet", "--bare", "--initial-branch", "main");
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("First");
        _repository.Git("remote", "add", "origin", _upstream);
        _repository.Git("push", "--quiet", "--set-upstream", "origin", "main");
        _other.Git("remote", "add", "origin", _upstream);
        _other.Git("fetch", "--quiet", "origin");
        _other.Git("reset", "--quiet", "--hard", "origin/main");
        _other.WriteFile("b.txt", "b\n");
        _other.Commit("Other");
        _other.Git("push", "--quiet", "origin", "main");
        _host = await TestBurlHost.StartAsync();
        _client = _host.CreateAuthenticatedClient();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _host.DisposeAsync();
        _repository.Dispose();
        _other.Dispose();
        TestDirectory.Delete(_upstream);
    }

    [Fact]
    public async Task Fetch_reports_progress_to_the_subscribed_client_and_ends_the_stream()
    {
        var id = await OpenAsync();
        using var subscription = await _client.GetAsync($"/api/repos/{id}/operations/fetch-1/progress", HttpCompletionOption.ResponseHeadersRead, Ct);
        subscription.Content.Headers.ContentType?.MediaType.ShouldBe("text/event-stream");
        using var reader = new StreamReader(await subscription.Content.ReadAsStreamAsync(Ct));
        (await reader.ReadLineAsync(Ct)).ShouldBe("event: ready");

        using (var fetch = await _client.PostAsJsonAsync($"/api/repos/{id}/fetch", new FetchRequest("origin", "fetch-1"), Ct))
        {
            fetch.StatusCode.ShouldBe(HttpStatusCode.NoContent, await fetch.Content.ReadAsStringAsync(Ct));
        }

        var rest = await reader.ReadToEndAsync(Ct);
        rest.ShouldContain("event: progress");
        _repository.Git("rev-parse", "origin/main").ShouldBe(_other.Git("rev-parse", "HEAD"));

        using var remotes = await _client.GetAsync($"/api/repos/{id}/remotes", Ct);
        (await remotes.Content.ReadFromJsonAsync<RemoteInfo[]>(Ct)).ShouldBe([new RemoteInfo("origin", _upstream)]);
    }

    [Fact]
    public async Task Pull_and_push_report_why_they_cannot_continue()
    {
        _repository.WriteFile("c.txt", "c\n");
        _repository.Commit("Local");
        var id = await OpenAsync();

        using (var push = await _client.PostAsJsonAsync($"/api/repos/{id}/push", new PushRequest(null, null, null), Ct))
        {
            push.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            var problem = await push.Content.ReadFromJsonAsync<JsonElement>(Ct);
            problem.GetProperty("type").GetString().ShouldEndWith("/push-rejected");
            problem.GetProperty("reason").GetString().ShouldBe("fetch-first");
        }

        using (var pull = await _client.PostAsJsonAsync($"/api/repos/{id}/pull", new PullRequest(null, null), Ct))
        {
            pull.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            var problem = await pull.Content.ReadFromJsonAsync<JsonElement>(Ct);
            problem.GetProperty("type").GetString().ShouldEndWith("/pull-not-fast-forward");
        }

        _repository.Git("switch", "--quiet", "--create", "topic");
        using (var upstream = await _client.PostAsJsonAsync($"/api/repos/{id}/push", new PushRequest(null, null, null), Ct))
        {
            upstream.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            var problem = await upstream.Content.ReadFromJsonAsync<JsonElement>(Ct);
            problem.GetProperty("type").GetString().ShouldEndWith("/upstream-missing");
            problem.GetProperty("branch").GetString().ShouldBe("topic");
        }

        using var invalid = await _client.PostAsJsonAsync($"/api/repos/{id}/fetch", new FetchRequest(null, "not valid"), Ct);
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    private async Task<string> OpenAsync()
    {
        using var response = await _client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(_repository.Path), Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var id = (await response.Content.ReadFromJsonAsync<RepositoryInfo>(Ct))!.Id;

        // The upstream is a repository on this machine, whose hooks a push runs.
        using var trust = await _client.PutAsync($"/api/repos/{id}/trust", null, Ct);
        trust.StatusCode.ShouldBe(HttpStatusCode.OK, await trust.Content.ReadAsStringAsync(Ct));
        return id;
    }
}
