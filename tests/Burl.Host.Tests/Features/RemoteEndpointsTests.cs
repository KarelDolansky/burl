using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Burl.Core.Remotes;
using Burl.Host.Features.Remotes;
using Burl.Host.Features.Repositories;
using Burl.Host.Features.Settings;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;
using Microsoft.Extensions.DependencyInjection;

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
    public async Task Background_fetch_runs_once_it_is_turned_on()
    {
        await using var host = await StartBackgroundFetchHostAsync();
        using var client = host.CreateAuthenticatedClient();
        await OpenAsync(client, trust: true);
        var pushed = _other.Git("rev-parse", "HEAD");
        await Task.Delay(SeveralChecks, Ct);
        FetchedMain().ShouldNotBe(pushed);

        await TurnOnBackgroundFetchAsync(host);

        await WaitUntilFetchedAsync(pushed);
    }

    [Fact]
    public async Task Background_fetch_that_failed_is_tried_again_at_the_next_check()
    {
        var failed = Path.Combine(_repository.Path, ".git", "failed-once").Replace('\\', '/');
        _repository.Git("config", "remote.origin.uploadpack", $"if mkdir '{failed}' 2>/dev/null; then exit 1; fi; git-upload-pack");
        await using var host = await StartBackgroundFetchHostAsync();
        using var client = host.CreateAuthenticatedClient();
        await OpenAsync(client, trust: true);

        await TurnOnBackgroundFetchAsync(host);

        await WaitUntilFetchedAsync(_other.Git("rev-parse", "HEAD"));
        Directory.Exists(failed).ShouldBeTrue();
    }

    [Fact]
    public async Task Background_fetch_leaves_a_repository_alone_that_is_not_trusted()
    {
        await using var host = await StartBackgroundFetchHostAsync();
        using var client = host.CreateAuthenticatedClient();
        await OpenAsync(client, trust: false);
        var before = FetchedMain();

        await TurnOnBackgroundFetchAsync(host);
        await Task.Delay(SeveralChecks, Ct);

        FetchedMain().ShouldBe(before);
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
    public async Task Progress_of_a_closed_repository_is_not_found_also_for_an_event_stream()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/repos/closed/operations/fetch-1/progress");
        request.Headers.Accept.ParseAdd("text/event-stream");

        using var response = await _client.SendAsync(request, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Pull_and_push_report_why_they_cannot_continue()
    {
        _repository.WriteFile("c.txt", "c\n");
        _repository.Commit("Local");
        var id = await OpenAsync();

        using (var push = await _client.PostAsJsonAsync($"/api/repos/{id}/push", new PushRequest(null, null, null, null, null), Ct))
        {
            push.StatusCode.ShouldBe(HttpStatusCode.Conflict, await push.Content.ReadAsStringAsync(Ct));
            var problem = await push.Content.ReadFromJsonAsync<JsonElement>(Ct);
            problem.GetProperty("type").GetString().ShouldEndWith("/push-rejected");
            problem.GetProperty("reason").GetString().ShouldBe("fetch-first");
            problem.GetProperty("branch").GetString().ShouldBe("main");
            problem.GetProperty("replaced").ValueKind.ShouldBe(JsonValueKind.Null);
        }

        _repository.Git("fetch", "--quiet");
        using (var push = await _client.PostAsJsonAsync($"/api/repos/{id}/push", new PushRequest(null, null, null, null, null), Ct))
        {
            push.StatusCode.ShouldBe(HttpStatusCode.Conflict, await push.Content.ReadAsStringAsync(Ct));
            var problem = await push.Content.ReadFromJsonAsync<JsonElement>(Ct);
            problem.GetProperty("type").GetString().ShouldEndWith("/push-rejected");
            problem.GetProperty("reason").GetString().ShouldBe("non-fast-forward");
            var replaced = problem.GetProperty("replaced");
            replaced.GetProperty("count").GetInt32().ShouldBe(1);
            replaced.GetProperty("isWholeBranch").GetBoolean().ShouldBeFalse();
            var latest = replaced.GetProperty("latest").EnumerateArray().ShouldHaveSingleItem();
            latest.GetProperty("id").GetString().ShouldBe(_other.Git("rev-parse", "HEAD").Trim());
            latest.GetProperty("subject").GetString().ShouldNotBeNullOrEmpty();
        }

        using (var pull = await _client.PostAsJsonAsync($"/api/repos/{id}/pull", new PullRequest(null, null, null), Ct))
        {
            pull.StatusCode.ShouldBe(HttpStatusCode.Conflict, await pull.Content.ReadAsStringAsync(Ct));
            var problem = await pull.Content.ReadFromJsonAsync<JsonElement>(Ct);
            problem.GetProperty("type").GetString().ShouldEndWith("/pull-not-fast-forward");
            problem.GetProperty("branch").GetString().ShouldBe("main");
        }

        _repository.Git("switch", "--quiet", "--create", "topic");
        using (var upstream = await _client.PostAsJsonAsync($"/api/repos/{id}/push", new PushRequest(null, null, null, null, null), Ct))
        {
            upstream.StatusCode.ShouldBe(HttpStatusCode.Conflict, await upstream.Content.ReadAsStringAsync(Ct));
            var problem = await upstream.Content.ReadFromJsonAsync<JsonElement>(Ct);
            problem.GetProperty("type").GetString().ShouldEndWith("/upstream-missing");
            problem.GetProperty("branch").GetString().ShouldBe("topic");
        }

        using (var moved = await _client.PostAsJsonAsync($"/api/repos/{id}/push", new PushRequest("main", null, null, true, null), Ct))
        {
            moved.StatusCode.ShouldBe(HttpStatusCode.Conflict, await moved.Content.ReadAsStringAsync(Ct));
            var problem = await moved.Content.ReadFromJsonAsync<JsonElement>(Ct);
            problem.GetProperty("type").GetString().ShouldEndWith("/branch-changed");
        }

        using var invalid = await _client.PostAsJsonAsync($"/api/repos/{id}/fetch", new FetchRequest(null, "not valid"), Ct);
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_push_sends_only_the_commit_that_its_preview_showed()
    {
        _repository.Git("switch", "--quiet", "--create", "feat/x");
        _repository.WriteFile("c.txt", "c\n");
        var shown = _repository.Commit("Local");
        var id = await OpenAsync();

        var preview = await _client.GetFromJsonAsync<JsonElement>($"/api/repos/{id}/push/preview?branch=feat%2Fx&remote=origin", Ct);
        preview.GetProperty("commit").GetString().ShouldBe(shown);
        preview.GetProperty("state").GetString().ShouldBe("Missing");
        preview.GetProperty("trackingBranch").GetString().ShouldBe("origin/feat/x");
        preview.GetProperty("commits").GetProperty("count").GetInt32().ShouldBe(1);
        preview.GetProperty("commits").GetProperty("latest").EnumerateArray().ShouldHaveSingleItem().GetProperty("subject").GetString().ShouldBe("Local");

        _repository.WriteFile("c.txt", "more\n");
        var next = _repository.Commit("Later");
        using (var moved = await _client.PostAsJsonAsync($"/api/repos/{id}/push", new PushRequest("feat/x", "origin", shown, null, null), Ct))
        {
            moved.StatusCode.ShouldBe(HttpStatusCode.Conflict, await moved.Content.ReadAsStringAsync(Ct));
            var problem = await moved.Content.ReadFromJsonAsync<JsonElement>(Ct);
            problem.GetProperty("type").GetString().ShouldEndWith("/branch-moved");
            problem.GetProperty("branch").GetString().ShouldBe("feat/x");
        }

        using var push = await _client.PostAsJsonAsync($"/api/repos/{id}/push", new PushRequest("feat/x", "origin", next, null, null), Ct);
        push.StatusCode.ShouldBe(HttpStatusCode.OK, await push.Content.ReadAsStringAsync(Ct));

        using var missing = await _client.GetAsync($"/api/repos/{id}/push/preview?branch=feat%2Fx&remote=elsewhere", Ct);
        missing.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    private static TimeSpan SeveralChecks => TimeSpan.FromSeconds(2.5);

    private static Task<TestBurlHost> StartBackgroundFetchHostAsync() =>
        TestBurlHost.StartAsync(new Dictionary<string, string?> { [BackgroundFetchOptions.SectionName + ":CheckInterval"] = "00:00:01" });

    private static async Task TurnOnBackgroundFetchAsync(TestBurlHost host) =>
        await host.Services.GetRequiredService<SettingsStore>().SetPreferencesAsync(Preferences.Default with { FetchInBackground = true }, Ct);

    private async Task WaitUntilFetchedAsync(string commit)
    {
        var waiting = Stopwatch.StartNew();
        while (FetchedMain() != commit)
        {
            waiting.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(30), "The repository was not fetched.");
            await Task.Delay(TimeSpan.FromMilliseconds(50), Ct);
        }
    }

    private string FetchedMain() => _repository.Git("rev-parse", "refs/remotes/origin/main");

    private Task<string> OpenAsync() => OpenAsync(_client, trust: true);

    /// <summary>The upstream is a repository on this machine, whose hooks a push runs, so writes need trust.</summary>
    private async Task<string> OpenAsync(HttpClient client, bool trust)
    {
        using var response = await client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(_repository.Path), Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var id = (await response.Content.ReadFromJsonAsync<RepositoryInfo>(Ct))!.Id;
        if (trust)
        {
            using var trusted = await client.PutAsync($"/api/repos/{id}/trust", null, Ct);
            trusted.StatusCode.ShouldBe(HttpStatusCode.OK, await trusted.Content.ReadAsStringAsync(Ct));
        }

        return id;
    }
}
