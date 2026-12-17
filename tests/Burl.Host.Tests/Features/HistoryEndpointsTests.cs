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
