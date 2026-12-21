using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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
