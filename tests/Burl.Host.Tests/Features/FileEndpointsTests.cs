using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Burl.Core.Blame;
using Burl.Core.Files;
using Burl.Core.History;
using Burl.Host.Features.Repositories;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Host.Tests.Features;

public sealed class FileEndpointsTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly TestRepository _repository = TestRepository.Create();
    private TestBurlHost _host = null!;
    private HttpClient _client = null!;
    private string _first = null!;
    private string _second = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _repository.WriteFile("src/a.txt", "one\ntwo\n").WriteFile("README.md", "readme\n");
        _first = _repository.Commit("First");
        _repository.WriteFile("src/a.txt", "one\nTWO\n");
        _second = _repository.Commit("Second");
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
    public async Task Tree_lists_a_directory_at_a_revision()
    {
        var id = await OpenAsync();

        var top = await GetAsync<TreeListing>($"/api/repos/{id}/tree");
        var src = await GetAsync<TreeListing>($"/api/repos/{id}/tree?rev={_first}&path=src");

        top.Commit.ShouldBe(_second);
        top.Entries.Select(entry => (entry.Path, entry.Kind)).ShouldBe([("src", TreeEntryKind.Directory), ("README.md", TreeEntryKind.File)]);
        src.Commit.ShouldBe(_first);
        src.Entries.ShouldHaveSingleItem().Path.ShouldBe("src/a.txt");
    }

    [Fact]
    public async Task Blame_streams_the_commit_of_every_line()
    {
        var id = await OpenAsync();

        var chunks = await GetAsync<List<BlameChunk>>($"/api/repos/{id}/blame?rev=HEAD&path=src%2Fa.txt");

        chunks.Sum(chunk => chunk.LineCount).ShouldBe(2);
        chunks.Single(chunk => chunk.StartLine == 1).CommitId.ShouldBe(_first);
        var changed = chunks.Single(chunk => chunk.StartLine == 2);
        changed.CommitId.ShouldBe(_second);
        changed.Commit.ShouldNotBeNull().PreviousCommit.ShouldBe(_first);
    }

    [Fact]
    public async Task File_history_lists_the_commits_that_changed_the_file()
    {
        var id = await OpenAsync();

        var newest = await GetAsync<List<FileRevision>>($"/api/repos/{id}/file-history?rev=HEAD&path=src%2Fa.txt&take=1");
        var rest = await GetAsync<List<FileRevision>>($"/api/repos/{id}/file-history?rev=HEAD&path=src%2Fa.txt&skip=1");

        newest.ShouldHaveSingleItem().Commit.Id.ShouldBe(_second);
        rest.ShouldHaveSingleItem().Commit.Id.ShouldBe(_first);
    }

    [Fact]
    public async Task Line_history_lists_the_commits_that_changed_the_lines()
    {
        var id = await OpenAsync();

        var first = await GetAsync<LineHistoryPage>($"/api/repos/{id}/line-history?rev=HEAD&path=src%2Fa.txt&start=1&end=1");
        var second = await GetAsync<LineHistoryPage>($"/api/repos/{id}/line-history?rev=HEAD&path=src%2Fa.txt&start=2&end=9");

        first.Commits.Select(commit => commit.Id).ShouldBe([_first]);
        second.Commits.Select(commit => commit.Id).ShouldBe([_second, _first]);
        second.EndLine.ShouldBe(2);
    }

    [Fact]
    public async Task Line_diff_shows_the_range_in_one_commit()
    {
        var id = await OpenAsync();

        var diff = await GetAsync<LineRangeDiff>($"/api/repos/{id}/line-history/diff?rev=HEAD&path=src%2Fa.txt&start=2&end=2&commit={_second}");

        diff.Hunks.ShouldHaveSingleItem().Lines.Select(line => (line.Kind, line.Text)).ShouldBe(
            [(PatchLineKind.Deleted, "two"), (PatchLineKind.Added, "TWO")]);
    }

    [Theory]
    [InlineData("line-history/diff?rev=HEAD&path=README.md&start=1&end=1&commit=abc", "invalid-argument")]
    [InlineData("file-history?rev=HEAD&path=src", "path-not-found")]
    [InlineData("file-history?rev=HEAD&path=README.md&take=0", "invalid-argument")]
    [InlineData("line-history?rev=HEAD&path=README.md&start=2&end=2", "invalid-argument")]
    [InlineData("line-history?rev=no-such-branch&path=README.md&start=1&end=1", "revision-not-found")]
    [InlineData("tree?path=missing", "path-not-found")]
    [InlineData("tree?rev=no-such-branch", "revision-not-found")]
    [InlineData("tree?path=..%2Foutside", "invalid-path")]
    [InlineData("blame?rev=HEAD&path=src", "path-not-found")]
    [InlineData("blame?rev=no-such-branch&path=README.md", "revision-not-found")]
    [InlineData("blame?rev=HEAD&path=.git%2Fconfig", "invalid-path")]
    public async Task Problems_name_what_is_wrong(string query, string type)
    {
        var id = await OpenAsync();

        using var response = await _client.GetAsync($"/api/repos/{id}/{query}", Ct);

        response.StatusCode.ShouldBeOneOf(HttpStatusCode.NotFound, HttpStatusCode.BadRequest);
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString().ShouldEndWith("/" + type);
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
