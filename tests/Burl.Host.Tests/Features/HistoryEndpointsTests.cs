using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Burl.Core.History;
using Burl.Core.Refs;
using Burl.Host.Features.Repositories;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Host.Tests.Features;

public sealed class HistoryEndpointsTests : IAsyncLifetime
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
        _repository.WriteFile("src/a.txt", "one\n");
        _first = _repository.Commit("First");
        _repository.WriteFile("b.txt", "b\n");
        _second = _repository.Commit("Second");
        _repository.Git("tag", "v1.0", _first);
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
    public async Task Refs_lists_branches_and_tags()
    {
        var id = await OpenAsync();

        var refs = await GetAsync<List<GitRef>>($"/api/repos/{id}/refs");

        refs.ShouldBe(
        [
            new GitRef(RefKind.Branch, "main", "refs/heads/main", _second, IsHead: true),
            new GitRef(RefKind.Tag, "v1.0", "refs/tags/v1.0", _first, IsHead: false),
        ]);
    }

    [Fact]
    public async Task Log_pages_and_filters_by_revision_and_path()
    {
        var id = await OpenAsync();

        var all = await GetAsync<LogPage>($"/api/repos/{id}/log");
        var page = await GetAsync<LogPage>($"/api/repos/{id}/log?take=1");
        var tag = await GetAsync<LogPage>($"/api/repos/{id}/log?ref=v1.0");
        var path = await GetAsync<LogPage>($"/api/repos/{id}/log?path=src/a.txt&skip=0");

        all.Commits.Select(c => c.Id).ShouldBe([_second, _first]);
        page.Commits.ShouldHaveSingleItem().Subject.ShouldBe("Second");
        page.HasMore.ShouldBeTrue();
        tag.Commits.Select(c => c.Id).ShouldBe([_first]);
        path.Commits.Select(c => c.Id).ShouldBe([_first]);
    }

    [Fact]
    public async Task Log_with_an_unknown_revision_is_404()
    {
        var id = await OpenAsync();

        using var response = await _client.GetAsync($"/api/repos/{id}/log?ref=no-such-branch", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString().ShouldEndWith("/revision-not-found");
    }

    [Theory]
    [InlineData("take=0")]
    [InlineData("take=1001")]
    [InlineData("skip=-1")]
    [InlineData("path=../outside")]
    public async Task Log_rejects_bad_arguments(string query)
    {
        var id = await OpenAsync();

        using var response = await _client.GetAsync($"/api/repos/{id}/log?{query}", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Log_takes_several_values_of_a_filter_and_the_text_search()
    {
        _repository.Git("switch", "--quiet", "--create", "side", _first);
        _repository.WriteFile("side.txt", "side\n");
        var side = _repository.Commit("Side work");
        _repository.Git("switch", "--quiet", "main");
        var id = await OpenAsync();

        var refs = await GetAsync<LogPage>($"/api/repos/{id}/log?ref=main&ref=side");
        var range = await GetAsync<LogPage>($"/api/repos/{id}/log?ref=main..side");
        var all = await GetAsync<LogPage>($"/api/repos/{id}/log?all=true&path=b.txt&path=side.txt");
        var text = await GetAsync<LogPage>($"/api/repos/{id}/log?all=true&text=side%20WORK");
        var caseSensitive = await GetAsync<LogPage>($"/api/repos/{id}/log?all=true&text=side%20WORK&matchCase=true");
        var author = await GetAsync<LogPage>($"/api/repos/{id}/log?author={GitCli.AuthorEmail}&since=2024-01-15T09:01:00Z");

        refs.Commits.Select(c => c.Id).ShouldBe([side, _second, _first], ignoreOrder: true);
        range.Commits.Select(c => c.Id).ShouldBe([side]);
        all.Commits.Select(c => c.Id).ShouldBe([side, _second], ignoreOrder: true);
        text.Commits.ShouldHaveSingleItem().Id.ShouldBe(side);
        caseSensitive.Commits.ShouldBeEmpty();
        author.Commits.Select(c => c.Id).ShouldBe([_second]);
    }

    [Fact]
    public async Task Log_with_an_invalid_regular_expression_is_400()
    {
        var id = await OpenAsync();

        using var response = await _client.GetAsync($"/api/repos/{id}/log?text=%28unclosed&regex=true", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("detail").GetString().ShouldNotBeNull().ShouldContain("regular expression");
    }

    [Fact]
    public async Task Commit_returns_the_detail_and_its_files()
    {
        var id = await OpenAsync();

        var byId = await GetAsync<CommitDetail>($"/api/repos/{id}/commit/{_second}");
        var byName = await GetAsync<CommitDetail>($"/api/repos/{id}/commit/HEAD~1");

        byId.Parents.ShouldBe([_first]);
        byId.Message.ShouldBe("Second\n");
        byId.Files.ShouldHaveSingleItem().Path.ShouldBe("b.txt");
        byName.Id.ShouldBe(_first);
    }

    [Fact]
    public async Task Commit_accepts_a_revision_with_a_slash_and_reports_an_unknown_one()
    {
        _repository.Git("branch", "feature/x", _first);
        var id = await OpenAsync();

        var branch = await GetAsync<CommitDetail>($"/api/repos/{id}/commit/feature/x");
        using var missing = await _client.GetAsync($"/api/repos/{id}/commit/no-such", Ct);

        branch.Id.ShouldBe(_first);
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Authors_lists_the_authors()
    {
        var id = await OpenAsync();

        var authors = await GetAsync<Authors>($"/api/repos/{id}/authors");

        authors.All.ShouldBe([new Author(GitCli.AuthorName, GitCli.AuthorEmail, 2)]);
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
