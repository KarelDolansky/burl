using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Burl.Host.Features.Repositories;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Host.Tests.Features;

[Collection(nameof(RunsAlone))]
public sealed class GitSettingsEndpointsTests : IAsyncLifetime
{
    private readonly TestHome _home = new();
    private readonly TestRepository _repository = TestRepository.Create();
    private TestBurlHost _host = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await TestBurlHost.StartAsync();
        _client = _host.CreateAuthenticatedClient();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _host.DisposeAsync();
        _repository.Dispose();
        _home.Dispose();
    }

    [Fact]
    public async Task A_setting_for_all_repositories_is_changed_and_undone()
    {
        _home.Config = "[user]\n\tname = Bob Example # at work\n";

        using var response = await ChangeAsync("/api/git-settings", ("UserName", "Alice Example"), ("PullRebase", "true"));

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var changed = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        changed.GetProperty("lostComments").EnumerateArray().Select(comment => comment.GetString()).ShouldBe(["# at work"]);
        _home.Config.ShouldBe("[user]\n\tname = Alice Example\n[pull]\n\trebase = true\n");
        var name = await SettingAsync("/api/git-settings", "UserName");
        name.GetProperty("current").GetProperty("value").GetString().ShouldBe("Alice Example");
        name.GetProperty("current").GetProperty("origin").GetString().ShouldBe("AllRepositories");
        name.GetProperty("otherwise").GetProperty("origin").GetString().ShouldBe("Default");

        using var undone = await _client.PostAsJsonAsync("/api/git-settings/undo", new { id = changed.GetProperty("id").GetString() }, Ct);
        undone.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        _home.Config.ShouldBe("[user]\n\tname = Bob Example # at work\n");
        using var again = await _client.PostAsJsonAsync("/api/git-settings/undo", new { id = changed.GetProperty("id").GetString() }, Ct);
        (await ProblemTypeAsync(again, HttpStatusCode.Conflict)).ShouldBe("git-settings-not-undone");
    }

    [Fact]
    public async Task A_setting_of_a_repository_is_changed_and_undone()
    {
        var id = await OpenAsync();
        var url = $"/api/repos/{id}/git-settings";
        _home.Config = "[user]\n\tname = Bob Example\n";

        using var response = await ChangeAsync(url, ("UserName", "Alice Example"));

        var changed = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        _repository.Git("config", "--local", "user.name").ShouldBe("Alice Example");
        var name = await SettingAsync(url, "UserName");
        name.GetProperty("current").GetProperty("origin").GetString().ShouldBe("Repository");
        name.GetProperty("otherwise").GetProperty("value").GetString().ShouldBe("Bob Example");

        using var undone = await _client.PostAsJsonAsync(url + "/undo", new { id = changed.GetProperty("id").GetString() }, Ct);
        undone.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        _repository.TryGit("config", "--local", "user.name").ExitCode.ShouldBe(1);
        _home.Config.ShouldBe("[user]\n\tname = Bob Example\n");
    }

    [Fact]
    public async Task A_change_that_is_refused_says_why()
    {
        const string Config = "[user]\n\temail = a@example.com\n\temail = b@example.com\n";
        _home.Config = Config;

        using var twice = await ChangeAsync("/api/git-settings", ("UserEmail", "alice@example.com"));
        (await ProblemTypeAsync(twice, HttpStatusCode.Conflict)).ShouldBe("git-setting-not-changed");
        using var invalid = await ChangeAsync("/api/git-settings", ("PullFf", "maybe"));
        (await ProblemTypeAsync(invalid, HttpStatusCode.BadRequest)).ShouldBe("invalid-argument");
        using var none = await ChangeAsync("/api/git-settings");
        (await ProblemTypeAsync(none, HttpStatusCode.BadRequest)).ShouldBe("invalid-argument");
        using var unknown = await ChangeAsync("/api/git-settings", ("CoreEditor", "vim"));
        unknown.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        _home.Config.ShouldBe(Config);
    }

    /// <summary>The user's own config is not watched, and a repository reads the algorithm when it is opened.</summary>
    [Fact]
    public async Task Open_repositories_use_a_new_diff_algorithm_at_once()
    {
        // Patience keeps the line that is there only once, myers the most lines.
        const string Old = "x\nx\nunique\nx\nx\nx\n";
        const string New = "x\nx\nx\nx\nunique\n";
        _home.Config = "[diff]\n\talgorithm = myers\n";
        var id = await OpenAsync();
        var myers = await HunksAsync(id, Old, New);

        using var changed = await ChangeAsync("/api/git-settings", ("DiffAlgorithm", "patience"));

        changed.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await HunksAsync(id, Old, New)).ShouldNotBe(myers);
        var change = (await changed.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetString();
        using var undone = await _client.PostAsJsonAsync("/api/git-settings/undo", new { id = change }, Ct);
        undone.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await HunksAsync(id, Old, New)).ShouldBe(myers);
    }

    private Task<HttpResponseMessage> ChangeAsync(string url, params (string Name, string? Value)[] changes) =>
        _client.PostAsJsonAsync(url, new { changes = changes.Select(change => new { name = change.Name, value = change.Value }) }, Ct);

    private async Task<JsonElement> SettingAsync(string url, string name) =>
        (await _client.GetFromJsonAsync<JsonElement>(url, Ct)).GetProperty("editable").EnumerateArray().Single(setting => setting.GetProperty("name").GetString() == name);

    private async Task<string> HunksAsync(string repository, string oldContent, string newContent)
    {
        using var response = await _client.PostAsJsonAsync($"/api/repos/{repository}/diff/hunks-for-texts", new { oldContent, newContent }, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return await response.Content.ReadAsStringAsync(Ct);
    }

    private static async Task<string> ProblemTypeAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        response.StatusCode.ShouldBe(expected, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString()!.Split('/')[^1];
    }

    private async Task<string> OpenAsync()
    {
        using var response = await _client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(_repository.Path), Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<RepositoryInfo>(Ct))!.Id;
    }
}
