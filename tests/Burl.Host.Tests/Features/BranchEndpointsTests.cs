using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Burl.Core.Compare;
using Burl.Core.Diff;
using Burl.Core.History;
using Burl.Core.Stashes;
using Burl.Core.Submodules;
using Burl.Core.Worktrees;
using Burl.Host.Features.Repositories;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Host.Tests.Features;

public sealed class BranchEndpointsTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly TestRepository _repository = TestRepository.Create();
    private TestBurlHost _host = null!;
    private HttpClient _client = null!;
    private string _fork = null!;
    private string _main = null!;
    private string _feature = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _repository.WriteFile("shared.txt", "shared\n");
        _fork = _repository.Commit("Fork");
        _repository.Git("branch", "feature");
        _repository.WriteFile("main.txt", "main\n");
        _main = _repository.Commit("Main");
        _repository.Git("switch", "--quiet", "feature");
        _repository.WriteFile("feature.txt", "feature\n");
        _feature = _repository.Commit("Feature");
        _repository.Git("switch", "--quiet", "main");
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
    public async Task Stashes_lists_each_stash_with_its_untracked_part()
    {
        _repository.WriteFile("main.txt", "changed\n").WriteFile("untracked.txt", "new\n");
        _repository.Git("stash", "push", "--quiet", "--include-untracked", "--message", "Work in progress");
        var id = await OpenAsync();

        var stash = (await GetAsync<List<StashEntry>>($"/api/repos/{id}/stashes")).ShouldHaveSingleItem();
        var untracked = await GetAsync<CommitDetail>($"/api/repos/{id}/commit/{stash.UntrackedCommit}");

        stash.Name.ShouldBe("stash@{0}");
        stash.Message.ShouldBe("On main: Work in progress");
        stash.BaseCommit.ShouldBe(_main);
        untracked.Files.ShouldHaveSingleItem().Path.ShouldBe("untracked.txt");
    }

    [Fact]
    public async Task Worktrees_lists_the_main_worktree_first()
    {
        var id = await OpenAsync();

        var worktree = (await GetAsync<List<Worktree>>($"/api/repos/{id}/worktrees")).ShouldHaveSingleItem();

        worktree.IsMain.ShouldBeTrue();
        worktree.IsCurrent.ShouldBeTrue();
        worktree.Head.ShouldBe(_main);
        worktree.Branch.ShouldBe("refs/heads/main");
    }

    [Fact]
    public async Task Submodules_is_empty_without_submodules()
    {
        var id = await OpenAsync();

        (await GetAsync<List<Submodule>>($"/api/repos/{id}/submodules")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Compare_is_three_dot_by_default()
    {
        var id = await OpenAsync();

        var threeDot = await GetAsync<Comparison>($"/api/repos/{id}/compare?a=main&b=feature");
        var twoDot = await GetAsync<Comparison>($"/api/repos/{id}/compare?a=main&b=feature&mode=TwoDot");

        threeDot.ShouldBe(threeDot with { A = _main, B = _feature, Mode = CompareMode.ThreeDot, MergeBase = _fork, From = _fork });
        threeDot.Files.ShouldBe([new CommitFileChange(ChangeType.Added, "feature.txt", null, null, 1, 0)]);
        twoDot.From.ShouldBe(_main);
        twoDot.Files.Select(file => (file.Type, file.Path)).ShouldBe([(ChangeType.Added, "feature.txt"), (ChangeType.Deleted, "main.txt")]);
    }

    [Fact]
    public async Task Compare_with_an_unknown_revision_is_404()
    {
        var id = await OpenAsync();

        using var response = await _client.GetAsync($"/api/repos/{id}/compare?a=main&b=no-such-branch", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Compare_of_unrelated_histories_from_their_merge_base_is_400()
    {
        _repository.Git("switch", "--quiet", "--orphan", "other");
        _repository.WriteFile("other.txt", "other\n");
        _repository.Commit("Other");
        var id = await OpenAsync();

        using var response = await _client.GetAsync($"/api/repos/{id}/compare?a=main&b=other&mode=ThreeDot", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    private async Task<string> OpenAsync()
    {
        using var response = await _client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(_repository.Path), Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<RepositoryInfo>(Json, Ct))!.Id;
    }

    private async Task<T> GetAsync<T>(string url)
    {
        using var response = await _client.GetAsync(url, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<T>(Json, Ct))!;
    }
}
