using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Burl.Core.Stashes;
using Burl.Host.Features.Repositories;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Host.Tests.Features;

public sealed class StashWriteEndpointsTests : IAsyncLifetime
{
    private readonly TestRepository _repository = TestRepository.Create();
    private TestBurlHost _host = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("First");
        _host = await TestBurlHost.StartAsync();
        _client = _host.CreateAuthenticatedClient();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _host.DisposeAsync();
        _repository.Dispose();
    }

    [Fact]
    public async Task Stashes_are_pushed_applied_and_dropped()
    {
        _repository.WriteFile("a.txt", "changed\n");
        _repository.WriteFile("new.txt", "new\n");
        var id = await OpenAsync();

        using (var push = await _client.PostAsJsonAsync($"/api/repos/{id}/stashes", new StashPushRequest("Half done", true), Ct))
        {
            push.StatusCode.ShouldBe(HttpStatusCode.OK, await push.Content.ReadAsStringAsync(Ct));
            (await push.Content.ReadFromJsonAsync<StashPushResponse>(Ct))!.Created.ShouldBeTrue();
        }

        _repository.Git("status", "--porcelain").ShouldBeEmpty();
        var stash = _repository.Git("rev-parse", "stash@{0}");

        using (var apply = await _client.PostAsJsonAsync($"/api/repos/{id}/stashes/apply", new StashApplyRequest(stash, null, null), Ct))
        {
            apply.StatusCode.ShouldBe(HttpStatusCode.OK, await apply.Content.ReadAsStringAsync(Ct));
            (await apply.Content.ReadFromJsonAsync<StashApplyResult>(Ct))!.Conflicts.ShouldBeFalse();
        }

        _repository.Git("status", "--porcelain").ShouldBe(" M a.txt\n?? new.txt");

        using (var drop = await _client.PostAsJsonAsync($"/api/repos/{id}/stashes/drop", new StashDropRequest(stash), Ct))
        {
            drop.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        using var missing = await _client.PostAsJsonAsync($"/api/repos/{id}/stashes/drop", new StashDropRequest(stash), Ct);
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await missing.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString().ShouldEndWith("/stash-not-found");
    }

    [Fact]
    public async Task Changes_that_a_merge_left_aside_are_added_to_the_stashes()
    {
        _repository.WriteFile("a.txt", "changed\n");
        var left = _repository.Git("stash", "create");
        _repository.Git("update-ref", "MERGE_AUTOSTASH", left);
        var id = await OpenAsync();
        (await _client.GetFromJsonAsync<JsonElement>($"/api/repos/{id}/status", Ct)).GetProperty("leftStash").GetString().ShouldBe(left);

        using (var keep = await _client.PostAsJsonAsync($"/api/repos/{id}/stashes/keep", new StashKeepRequest(left), Ct))
        {
            keep.StatusCode.ShouldBe(HttpStatusCode.NoContent, await keep.Content.ReadAsStringAsync(Ct));
        }

        _repository.Git("stash", "list", "--format=%H").ShouldBe(left);
        (await _client.GetFromJsonAsync<JsonElement>($"/api/repos/{id}/status", Ct)).GetProperty("leftStash").ValueKind.ShouldBe(JsonValueKind.Null);

        using var gone = await _client.PostAsJsonAsync($"/api/repos/{id}/stashes/keep", new StashKeepRequest(left), Ct);
        gone.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await gone.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString().ShouldEndWith("/stash-not-found");
    }

    [Fact]
    public async Task Stash_of_paths_leaves_the_other_changes()
    {
        _repository.WriteFile("a.txt", "changed\n");
        _repository.WriteFile("new.txt", "new\n");
        var id = await OpenAsync();

        using (var push = await _client.PostAsJsonAsync($"/api/repos/{id}/stashes", new StashPushRequest("One file", null, ["new.txt"]), Ct))
        {
            push.StatusCode.ShouldBe(HttpStatusCode.OK, await push.Content.ReadAsStringAsync(Ct));
        }

        _repository.Git("status", "--porcelain").ShouldBe(" M a.txt");

        using var outside = await _client.PostAsJsonAsync($"/api/repos/{id}/stashes", new StashPushRequest(null, null, ["../outside.txt"]), Ct);
        outside.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        _repository.Git("rm", "--quiet", "--force", "a.txt");
        using var removed = await _client.PostAsJsonAsync($"/api/repos/{id}/stashes", new StashPushRequest(null, null, ["a.txt"]), Ct);
        removed.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await removed.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString().ShouldEndWith("/path-not-stashable");
    }

    [Fact]
    public async Task Untracked_files_in_the_way_of_a_stash_are_named()
    {
        _repository.WriteFile("new.txt", "stashed\n");
        _repository.Git("stash", "push", "--quiet", "--include-untracked");
        _repository.WriteFile("new.txt", "other\n");
        var stash = _repository.Git("rev-parse", "stash@{0}");
        var id = await OpenAsync();

        using var apply = await _client.PostAsJsonAsync($"/api/repos/{id}/stashes/apply", new StashApplyRequest(stash, true, true), Ct);

        apply.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await apply.Content.ReadFromJsonAsync<JsonElement>(Ct);
        problem.GetProperty("type").GetString().ShouldEndWith("/stash-files-in-the-way");
        problem.GetProperty("paths").EnumerateArray().Select(path => path.GetString()).ShouldBe(["new.txt"]);
    }

    [Fact]
    public async Task Changes_that_git_was_told_to_ignore_are_named_and_kept()
    {
        _repository.WriteFile("settings.txt", "settings\n").Commit("Settings");
        _repository.Git("update-index", "--assume-unchanged", "settings.txt");
        _repository.WriteFile("settings.txt", "mine\n").WriteFile("a.txt", "changed\n");
        var id = await OpenAsync();

        using var stash = await _client.PostAsJsonAsync($"/api/repos/{id}/stashes", new StashPushRequest(null, null), Ct);

        stash.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await stash.Content.ReadFromJsonAsync<JsonElement>(Ct);
        problem.GetProperty("type").GetString().ShouldEndWith("/marked-files-changed");
        problem.GetProperty("paths").EnumerateArray().Select(path => path.GetString()).ShouldBe(["settings.txt"]);
        File.ReadAllText(_repository.FullPath("settings.txt")).ShouldBe("mine\n");
    }

    private async Task<string> OpenAsync()
    {
        using var response = await _client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(_repository.Path), Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<RepositoryInfo>(Ct))!.Id;
    }
}
