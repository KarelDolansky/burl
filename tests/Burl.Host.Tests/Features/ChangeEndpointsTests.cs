using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Burl.Core.Committing;
using Burl.Core.Diff;
using Burl.Host.Features.Repositories;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Host.Tests.Features;

public sealed class ChangeEndpointsTests : IAsyncLifetime
{
    private readonly TestRepository _repository = TestRepository.Create();
    private TestBurlHost _host = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Initial");
        _host = await TestBurlHost.StartAsync(new Dictionary<string, string?> { ["Burl:Git:IndexLockWait"] = "00:00:00.050" });
        _client = _host.CreateAuthenticatedClient();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _host.DisposeAsync();
        _repository.Dispose();
    }

    [Fact]
    public async Task Commit_message_help_has_the_template_and_recent_messages()
    {
        _repository.WriteFile("template.txt", "Why:\n# comment\n");
        _repository.Git("config", "commit.template", "template.txt");
        var id = await OpenAsync();

        var help = await _client.GetFromJsonAsync<CommitMessageHelp>($"/api/repos/{id}/commit-message", Ct);

        help!.Template.ShouldBe("Why:");
        help.Recent.ShouldBe(["Initial"]);
    }

    [Fact]
    public async Task Stage_and_unstage_change_the_index_only()
    {
        _repository.WriteFile("a.txt", "changed\n").WriteFile("new/b.txt", "b\n");
        var id = await OpenAsync();

        using (var staged = await _client.PostAsJsonAsync($"/api/repos/{id}/stage", new PathsRequest(["a.txt", "new/"]), Ct))
        {
            staged.StatusCode.ShouldBe(HttpStatusCode.NoContent, await staged.Content.ReadAsStringAsync(Ct));
        }

        _repository.Git("status", "--porcelain", "--untracked-files=all").ShouldBe("M  a.txt\nA  new/b.txt");

        using (var unstaged = await _client.PostAsJsonAsync($"/api/repos/{id}/unstage", new PathsRequest(["new/b.txt"]), Ct))
        {
            unstaged.StatusCode.ShouldBe(HttpStatusCode.NoContent, await unstaged.Content.ReadAsStringAsync(Ct));
        }

        _repository.Git("status", "--porcelain", "--untracked-files=all").ShouldBe("M  a.txt\n?? new/b.txt");
    }

    [Fact]
    public async Task Stage_is_refused_while_a_hook_is_not_trusted_and_allowed_once_trusted()
    {
        var hook = Path.Combine(_repository.GitDirectory, "hooks", "pre-commit");
        Directory.CreateDirectory(Path.GetDirectoryName(hook)!);
        File.WriteAllText(hook, "#!/bin/sh\nexit 0\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        _repository.WriteFile("a.txt", "changed\n");
        var id = await OpenAsync();

        var trust = await _client.GetFromJsonAsync<JsonElement>($"/api/repos/{id}/trust", Ct);
        trust.GetProperty("allowsWrites").GetBoolean().ShouldBeFalse();
        trust.GetProperty("isRestricted").GetBoolean().ShouldBeFalse();
        trust.GetProperty("writeCommandSettings")[0].GetProperty("key").GetString().ShouldBe("hooks/pre-commit");

        using (var refused = await _client.PostAsJsonAsync($"/api/repos/{id}/stage", new PathsRequest(["a.txt"]), Ct))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(Ct);
            problem.GetProperty("type").GetString().ShouldEndWith("/writes-not-allowed");
            problem.GetProperty("writeCommandSettings")[0].GetProperty("key").GetString().ShouldBe("hooks/pre-commit");
        }

        using (var trusted = await _client.PutAsync($"/api/repos/{id}/trust", null, Ct))
        {
            (await trusted.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("allowsWrites").GetBoolean().ShouldBeTrue();
        }

        using var staged = await _client.PostAsJsonAsync($"/api/repos/{id}/stage", new PathsRequest(["a.txt"]), Ct);
        staged.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        _repository.Git("status", "--porcelain").ShouldBe("M  a.txt");
    }

    [Fact]
    public async Task Stage_reports_a_held_index_lock()
    {
        _repository.WriteFile("a.txt", "changed\n");
        File.WriteAllText(Path.Combine(_repository.GitDirectory, "index.lock"), string.Empty);
        var id = await OpenAsync();

        using var response = await _client.PostAsJsonAsync($"/api/repos/{id}/stage", new PathsRequest(["a.txt"]), Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString().ShouldEndWith("/repository-locked");
    }

    [Fact]
    public async Task Discard_can_be_undone_once()
    {
        _repository.WriteFile("a.txt", "mine\n").WriteFile("new.txt", "new\n");
        var id = await OpenAsync();

        string backupId;
        using (var discarded = await _client.PostAsJsonAsync($"/api/repos/{id}/discard", new DiscardRequest(["a.txt", "new.txt"], null), Ct))
        {
            discarded.StatusCode.ShouldBe(HttpStatusCode.OK, await discarded.Content.ReadAsStringAsync(Ct));
            var result = await discarded.Content.ReadFromJsonAsync<JsonElement>(Ct);
            result.GetProperty("paths").EnumerateArray().Select(path => path.GetString()).ShouldBe(["a.txt", "new.txt"], ignoreOrder: true);
            backupId = result.GetProperty("backupId").GetString()!;
        }

        _repository.Git("status", "--porcelain", "--untracked-files=all").ShouldBeEmpty();
        (await _client.GetFromJsonAsync<JsonElement>($"/api/repos/{id}/discard", Ct)).EnumerateArray().ShouldHaveSingleItem().GetProperty("backupId").GetString().ShouldBe(backupId);

        using (var undone = await _client.PostAsync($"/api/repos/{id}/discard/{backupId}/undo", null, Ct))
        {
            undone.StatusCode.ShouldBe(HttpStatusCode.NoContent, await undone.Content.ReadAsStringAsync(Ct));
        }

        _repository.Git("status", "--porcelain", "--untracked-files=all").ShouldBe(" M a.txt\n?? new.txt");

        using var again = await _client.PostAsync($"/api/repos/{id}/discard/{backupId}/undo", null, Ct);
        again.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await again.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString().ShouldEndWith("/discard-not-found");
    }

    [Fact]
    public async Task A_discard_with_a_failed_hook_says_what_was_discarded()
    {
        _repository.WriteHook("post-checkout", "#!/bin/sh\necho 'tool not found' >&2\nexit 2\n");
        _repository.WriteFile("a.txt", "mine\n");
        var id = await OpenAsync();
        using (var trusted = await _client.PutAsync($"/api/repos/{id}/trust", null, Ct))
        {
            trusted.EnsureSuccessStatusCode();
        }

        using var response = await _client.PostAsJsonAsync($"/api/repos/{id}/discard", new DiscardRequest(["a.txt"], null), Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        problem.GetProperty("type").GetString().ShouldEndWith("/checkout-hook-failed");
        problem.GetProperty("output").GetString().ShouldBe("tool not found");
        problem.GetProperty("discarded").GetProperty("paths")[0].GetString().ShouldBe("a.txt");
        var backupId = problem.GetProperty("discarded").GetProperty("backupId").GetString();
        _repository.Git("status", "--porcelain").ShouldBeEmpty();
        using var undone = await _client.PostAsync($"/api/repos/{id}/discard/{backupId}/undo", null, Ct);
        undone.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        _repository.Git("status", "--porcelain").ShouldBe(" M a.txt");
    }

    [Fact]
    public async Task Undo_of_a_discard_is_refused_after_the_file_changed()
    {
        _repository.WriteFile("a.txt", "mine\n");
        var id = await OpenAsync();
        using var discarded = await _client.PostAsJsonAsync($"/api/repos/{id}/discard", new DiscardRequest(["a.txt"], null), Ct);
        var backupId = (await discarded.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("backupId").GetString();
        _repository.WriteFile("a.txt", "later\n");

        using var response = await _client.PostAsync($"/api/repos/{id}/discard/{backupId}/undo", null, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        problem.GetProperty("type").GetString().ShouldEndWith("/discard-undo-conflict");
        problem.GetProperty("paths")[0].GetString().ShouldBe("a.txt");
    }

    [Fact]
    public async Task Discard_of_files_too_large_to_copy_needs_consent()
    {
        await _host.DisposeAsync();
        _host = await TestBurlHost.StartAsync(new Dictionary<string, string?> { ["Burl:DiscardBackups:MaxBytes"] = "4" });
        _client.Dispose();
        _client = _host.CreateAuthenticatedClient();
        _repository.WriteFile("new.txt", "more than four bytes\n");
        var id = await OpenAsync();

        using (var refused = await _client.PostAsJsonAsync($"/api/repos/{id}/discard", new DiscardRequest(["new.txt"], null), Ct))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.RequestEntityTooLarge);
            var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(Ct);
            problem.GetProperty("type").GetString().ShouldEndWith("/discard-too-large");
            problem.GetProperty("maxBytes").GetInt64().ShouldBe(4);
        }

        using var discarded = await _client.PostAsJsonAsync($"/api/repos/{id}/discard", new DiscardRequest(["new.txt"], true), Ct);
        discarded.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await discarded.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("backupId").ValueKind.ShouldBe(JsonValueKind.Null);
        File.Exists(_repository.FullPath("new.txt")).ShouldBeFalse();
    }

    [Fact]
    public async Task Commit_commits_the_index_and_reports_a_refusal()
    {
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        _repository.WriteFile("a.txt", "changed\n");
        var id = await OpenAsync();

        using (var refused = await _client.PostAsJsonAsync($"/api/repos/{id}/commit", new CommitRequest("main", "Nothing staged", null, null, null), Ct))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(Ct);
            problem.GetProperty("type").GetString().ShouldEndWith("/commit-refused");
            problem.GetProperty("output").GetString().ShouldNotBeNull().ShouldContain("no changes added to commit");
        }

        using (var empty = await _client.PostAsJsonAsync($"/api/repos/{id}/commit", new CommitRequest("main", "  ", null, null, null), Ct))
        {
            empty.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        _repository.Git("add", "a.txt");
        using var committed = await _client.PostAsJsonAsync($"/api/repos/{id}/commit", new CommitRequest("main", "Change a\n\nWith a body.", null, null, null), Ct);
        committed.StatusCode.ShouldBe(HttpStatusCode.OK, await committed.Content.ReadAsStringAsync(Ct));
        var result = await committed.Content.ReadFromJsonAsync<JsonElement>(Ct);
        result.GetProperty("id").GetString().ShouldBe(_repository.Git("rev-parse", "HEAD"));
        result.GetProperty("summary").GetString().ShouldBe("Change a");
        _repository.Git("log", "-1", "--format=%an <%ae>%n%B").ShouldBe("Alice Example <alice@example.com>\nChange a\n\nWith a body.");
    }

    [Fact]
    public async Task Undo_commit_returns_the_message_and_asks_about_a_pushed_commit()
    {
        var parent = _repository.Git("rev-parse", "HEAD");
        _repository.WriteFile("a.txt", "changed\n");
        var commit = _repository.Commit("Change a");
        _repository.Git("update-ref", "refs/remotes/origin/main", commit);
        var id = await OpenAsync();

        using (var moved = await _client.PostAsJsonAsync($"/api/repos/{id}/commit/undo", new UndoCommitRequest("main", parent, null), Ct))
        {
            moved.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await moved.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString().ShouldEndWith("/head-moved");
        }

        using (var published = await _client.PostAsJsonAsync($"/api/repos/{id}/commit/undo", new UndoCommitRequest("main", commit, null), Ct))
        {
            published.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            var problem = await published.Content.ReadFromJsonAsync<JsonElement>(Ct);
            problem.GetProperty("type").GetString().ShouldEndWith("/commit-published");
            problem.GetProperty("remoteBranch").GetString().ShouldBe("origin/main");
        }

        using (var undone = await _client.PostAsJsonAsync($"/api/repos/{id}/commit/undo", new UndoCommitRequest("main", commit, true), Ct))
        {
            undone.StatusCode.ShouldBe(HttpStatusCode.OK, await undone.Content.ReadAsStringAsync(Ct));
            (await undone.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("message").GetString().ShouldBe("Change a");
        }

        _repository.Git("rev-parse", "HEAD").ShouldBe(parent);

        using var first = await _client.PostAsJsonAsync($"/api/repos/{id}/commit/undo", new UndoCommitRequest("main", parent, null), Ct);
        first.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await first.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString().ShouldEndWith("/commit-not-undoable");
    }

    [Fact]
    public async Task Stage_lines_stages_one_change_and_refuses_a_stale_selection()
    {
        _repository.WriteFile("b.txt", "1\n2\n3\n4\n5\n6\n7\n8\n");
        _repository.Commit("Numbers");
        _repository.WriteFile("b.txt", "1\nTWO\n3\n4\n5\n6\n7\nEIGHT\n");
        var id = await OpenAsync();
        var hunks = await _client.GetFromJsonAsync<JsonElement>($"/api/repos/{id}/diff/hunks?from=index&to=worktree&path=b.txt&whitespace=None", Ct);
        var shown = hunks.GetProperty("hunks").Deserialize<List<Hunk>>(JsonSerializerOptions.Web)!;

        using (var staged = await _client.PostAsJsonAsync($"/api/repos/{id}/stage-lines", new LinesRequest("b.txt", shown, [8], [8]), Ct))
        {
            staged.StatusCode.ShouldBe(HttpStatusCode.NoContent, await staged.Content.ReadAsStringAsync(Ct));
        }

        _repository.Git("diff", "--cached", "--unified=0", "--no-color", "b.txt").ShouldEndWith("@@ -8 +8 @@\n-8\n+EIGHT");

        using var stale = await _client.PostAsJsonAsync($"/api/repos/{id}/stage-lines", new LinesRequest("b.txt", shown, [2], [2]), Ct);
        stale.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await stale.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString().ShouldEndWith("/diff-changed");
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData(".git/config")]
    public async Task Stage_rejects_paths_outside_the_working_tree(string path)
    {
        var id = await OpenAsync();

        using var response = await _client.PostAsJsonAsync($"/api/repos/{id}/stage", new PathsRequest([path]), Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    private async Task<string> OpenAsync()
    {
        using var response = await _client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(_repository.Path), Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<RepositoryInfo>(Ct))!.Id;
    }
}
