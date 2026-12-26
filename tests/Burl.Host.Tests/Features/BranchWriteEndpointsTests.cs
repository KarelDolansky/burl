using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Burl.Host.Features.Repositories;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;
using Xunit.Sdk;

namespace Burl.Host.Tests.Features;

public sealed class BranchWriteEndpointsTests : IAsyncLifetime
{
    private readonly TestRepository _repository = TestRepository.Create();
    private TestBurlHost _host = null!;
    private HttpClient _client = null!;
    private string _first = string.Empty;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _repository.WriteFile("a.txt", "a\n");
        _first = _repository.Commit("First");
        _repository.WriteFile("a.txt", "b\n");
        _repository.Commit("Second");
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
    public async Task Branches_are_created_switched_renamed_and_deleted()
    {
        var id = await OpenAsync();

        await ExpectNoContentAsync($"/api/repos/{id}/branches", new CreateBranchRequest("topic", _first, true, null));
        _repository.Git("symbolic-ref", "--short", "HEAD").ShouldBe("topic");

        await ExpectNoContentAsync($"/api/repos/{id}/branches/switch", new SwitchBranchRequest("main", null));
        await ExpectNoContentAsync($"/api/repos/{id}/branches/rename", new RenameBranchRequest("topic", "old-topic"));
        await ExpectNoContentAsync($"/api/repos/{id}/branches/delete", new DeleteBranchRequest("old-topic", null));

        _repository.Git("branch", "--format=%(refname:short)").ShouldBe("main");
    }

    [Fact]
    public async Task Refusals_carry_gits_explanation()
    {
        _repository.Git("switch", "--quiet", "-c", "topic");
        _repository.WriteFile("c.txt", "c\n");
        _repository.Commit("Topic");
        _repository.Git("switch", "--quiet", "main");
        _repository.Git("branch", "older", _first);
        _repository.WriteFile("a.txt", "edited\n");
        var id = await OpenAsync();

        using (var notMerged = await _client.PostAsJsonAsync($"/api/repos/{id}/branches/delete", new DeleteBranchRequest("topic", null), Ct))
        {
            notMerged.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            var problem = await notMerged.Content.ReadFromJsonAsync<JsonElement>(Ct);
            problem.GetProperty("type").GetString().ShouldEndWith("/branch-not-merged");
            problem.GetProperty("branch").GetString().ShouldBe("topic");
            problem.GetProperty("commit").GetString().ShouldBe(_repository.Git("rev-parse", "topic"));
        }

        using (var moved = await _client.PostAsJsonAsync($"/api/repos/{id}/branches/delete", new DeleteBranchRequest("topic", _first), Ct))
        {
            moved.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await moved.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString().ShouldEndWith("/branch-moved");
        }

        using (var refused = await _client.PostAsJsonAsync($"/api/repos/{id}/branches/switch", new SwitchBranchRequest("older", null), Ct))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(Ct);
            problem.GetProperty("type").GetString().ShouldEndWith("/git-refused");
            problem.GetProperty("output").GetString().ShouldNotBeNull().ShouldContain("a.txt");
        }

        using var invalid = await _client.PostAsJsonAsync($"/api/repos/{id}/branches", new CreateBranchRequest("bad name", _first, null, null), Ct);
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Commits_without_a_branch_are_named_before_they_are_left()
    {
        _repository.Git("switch", "--quiet", "--detach");
        var commit = _repository.WriteFile("c.txt", "c\n").Commit("Work");
        var id = await OpenAsync();

        using (var question = await _client.PostAsJsonAsync($"/api/repos/{id}/branches/switch", new SwitchBranchRequest("main", null), Ct))
        {
            question.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            var problem = await question.Content.ReadFromJsonAsync<JsonElement>(Ct);
            problem.GetProperty("type").GetString().ShouldEndWith("/commits-left-behind");
            problem.GetProperty("commit").GetString().ShouldBe(commit);
            problem.GetProperty("count").GetInt32().ShouldBe(1);
        }

        await ExpectNoContentAsync($"/api/repos/{id}/branches", new CreateBranchRequest("work", commit, false, null));
        await ExpectNoContentAsync($"/api/repos/{id}/branches/switch", new SwitchBranchRequest("main", null));
        _repository.Git("branch", "--delete", "--force", "work");
        await ExpectNoContentAsync($"/api/repos/{id}/detach", new DetachRequest(commit, null));
        await ExpectNoContentAsync($"/api/repos/{id}/branches", new CreateBranchRequest("topic", _first, true, commit));

        _repository.Git("symbolic-ref", "--short", "HEAD").ShouldBe("topic");
    }

    [Fact]
    public async Task A_switch_with_a_failed_hook_is_reported_as_done()
    {
        _repository.Git("branch", "older", _first);
        _repository.WriteHook("post-checkout", "#!/bin/sh\necho 'tool not found' >&2\nexit 2\n");
        var id = await OpenAsync();
        using (var trusted = await _client.PutAsync($"/api/repos/{id}/trust", null, Ct))
        {
            trusted.EnsureSuccessStatusCode();
        }

        using var response = await _client.PostAsJsonAsync($"/api/repos/{id}/branches/switch", new SwitchBranchRequest("older", null), Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        problem.GetProperty("type").GetString().ShouldEndWith("/checkout-hook-failed");
        problem.GetProperty("output").GetString().ShouldBe("tool not found");
        _repository.Git("symbolic-ref", "--short", "HEAD").ShouldBe("older");
    }

    [Fact]
    public async Task A_switch_that_could_not_write_every_file_is_reported_as_done()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            throw SkipException.ForSkip("Uses the permissions of a folder.");
        }

        _repository.WriteFile("held/f.txt", "old\n");
        _repository.Commit("Third");
        _repository.Git("switch", "--quiet", "-c", "topic");
        _repository.WriteFile("a.txt", "c\n");
        _repository.WriteFile("held/f.txt", "new\n");
        _repository.Commit("Topic");
        _repository.Git("switch", "--quiet", "main");
        var directory = _repository.FullPath("held");
        var mode = File.GetUnixFileMode(directory);
        _repository.WriteFile(".git/info/attributes", "a.txt filter=hold\n");
        _repository.Git("config", "filter.hold.smudge", $"chmod 555 '{directory}'; cat");
        var id = await OpenAsync();
        using (var trusted = await _client.PutAsync($"/api/repos/{id}/trust", null, Ct))
        {
            trusted.EnsureSuccessStatusCode();
        }

        try
        {
            using var response = await _client.PostAsJsonAsync($"/api/repos/{id}/branches/switch", new SwitchBranchRequest("topic", null), Ct);

            response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
            problem.GetProperty("type").GetString().ShouldEndWith("/files-not-written");
            problem.GetProperty("title").GetString().ShouldBe("Done, but not all files were written");
            problem.GetProperty("output").GetString().ShouldNotBeNull().ShouldContain("held/f.txt");
        }
        finally
        {
            File.SetUnixFileMode(directory, mode);
        }
    }

    [Fact]
    public async Task A_reset_moves_the_branch_and_asks_about_pushed_commits()
    {
        var head = _repository.Git("rev-parse", "HEAD");
        _repository.Git("update-ref", "refs/remotes/origin/main", head);
        var id = await OpenAsync();
        var request = new { branch = "main", head, target = _first, mode = "KeepStaged" };

        using (var other = await _client.PostAsJsonAsync($"/api/repos/{id}/reset", request with { branch = "other" }, Ct))
        {
            other.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await other.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString().ShouldEndWith("/branch-changed");
        }

        using (var published = await _client.PostAsJsonAsync($"/api/repos/{id}/reset", request, Ct))
        {
            published.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            var problem = await published.Content.ReadFromJsonAsync<JsonElement>(Ct);
            problem.GetProperty("type").GetString().ShouldEndWith("/commit-published");
            problem.GetProperty("remoteBranch").GetString().ShouldBe("origin/main");
            problem.GetProperty("isUnreadable").GetBoolean().ShouldBeFalse();
        }

        await ExpectNoContentAsync($"/api/repos/{id}/reset", new { branch = "main", head, target = _first, mode = "KeepStaged", evenIfPublished = true });

        _repository.Git("rev-parse", "refs/heads/main").ShouldBe(_first);
        _repository.Git("diff", "--cached", "--name-only").ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Tags_are_created_and_deleted()
    {
        var id = await OpenAsync();

        await ExpectNoContentAsync($"/api/repos/{id}/tags", new CreateTagRequest("v1", _first, null));
        _repository.Git("rev-parse", "refs/tags/v1").ShouldBe(_first);
        using (var taken = await _client.PostAsJsonAsync($"/api/repos/{id}/tags", new CreateTagRequest("v1", _first, null), Ct))
        {
            taken.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        }

        using (var moved = await _client.PostAsJsonAsync($"/api/repos/{id}/tags/delete", new DeleteTagRequest("v1", new string('1', 40)), Ct))
        {
            moved.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await moved.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString().ShouldEndWith("/tag-moved");
        }

        await ExpectNoContentAsync($"/api/repos/{id}/tags/delete", new DeleteTagRequest("v1", _first));
        _repository.Git("tag", "--list").ShouldBeEmpty();
    }

    private async Task ExpectNoContentAsync<T>(string url, T body)
    {
        using var response = await _client.PostAsJsonAsync(url, body, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(Ct));
    }

    private async Task<string> OpenAsync()
    {
        using var response = await _client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(_repository.Path), Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<RepositoryInfo>(Ct))!.Id;
    }
}
