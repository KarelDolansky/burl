using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Burl.Host.Features.Repositories;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Host.Tests.Features;

public sealed class RepositoryCreationEndpointsTests : IAsyncLifetime
{
    private readonly TestRepository _source = TestRepository.Create();
    private readonly string _root = Directory.CreateTempSubdirectory("burl-create-").FullName;
    private TestBurlHost _host = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _source.WriteFile("a.txt", "a\n");
        _source.Commit("First");
        _host = await TestBurlHost.StartAsync();
        _client = _host.CreateAuthenticatedClient();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _host.DisposeAsync();
        _source.Dispose();
        TestDirectory.Delete(_root);
    }

    [Fact]
    public async Task Clone_reports_progress_and_returns_a_path_that_opens()
    {
        using var subscription = await _client.GetAsync("/api/repos/clone/clone-1/progress", HttpCompletionOption.ResponseHeadersRead, Ct);
        using var reader = new StreamReader(await subscription.Content.ReadAsStreamAsync(Ct));
        (await reader.ReadLineAsync(Ct)).ShouldBe("event: ready");

        using var clone = await _client.PostAsJsonAsync("/api/repos/clone", new CloneRequest(_source.Path, _root, "copy", "clone-1"), Ct);

        clone.StatusCode.ShouldBe(HttpStatusCode.OK, await clone.Content.ReadAsStringAsync(Ct));
        var created = await clone.Content.ReadFromJsonAsync<CreatedRepository>(Ct);
        created.ShouldBe(new CreatedRepository(Path.Combine(_root, "copy")));
        (await reader.ReadToEndAsync(Ct)).ShouldContain("event: progress");
        using var open = await _client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(created!.Path), Ct);
        open.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("")]
    [InlineData("a/b")]
    public async Task Clone_takes_only_a_plain_folder_name(string name)
    {
        using var clone = await _client.PostAsJsonAsync("/api/repos/clone", new CloneRequest(_source.Path, _root, name, null), Ct);

        clone.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        Directory.GetFileSystemEntries(_root).ShouldBeEmpty();
    }

    [Fact]
    public async Task Clone_reports_the_output_of_git()
    {
        using var clone = await _client.PostAsJsonAsync("/api/repos/clone", new CloneRequest(_root, _root, "copy", null), Ct);

        clone.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var problem = await clone.Content.ReadFromJsonAsync<JsonElement>(Ct);
        problem.GetProperty("type").GetString().ShouldEndWith("/repository-not-created");
        problem.GetProperty("output").GetString().ShouldNotBeNullOrEmpty();
    }

    [Fact]
    public async Task Init_creates_a_repository_once()
    {
        var directory = Path.Combine(_root, "new");

        using (var first = await _client.PostAsJsonAsync("/api/repos/init", new InitializeRequest(directory), Ct))
        {
            (await first.Content.ReadFromJsonAsync<CreatedRepository>(Ct)).ShouldBe(new CreatedRepository(directory));
        }

        using var second = await _client.PostAsJsonAsync("/api/repos/init", new InitializeRequest(directory), Ct);
        second.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await second.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("type").GetString().ShouldEndWith("/directory-not-usable");
    }
}
