using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Burl.Host.Editor;
using Burl.Host.Features.App;
using Burl.Host.Features.GitHub;
using Burl.Host.Features.Repositories;
using Burl.Host.Tests.Editor;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Burl.Host.Tests.Features;

public sealed class GitHubEndpointsTests : IAsyncLifetime
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly RecordingStarter _starter = new();
    private TestBurlHost _host = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Initial");
        _host = await TestBurlHost.StartAsync(services: services => services.AddSingleton<IProcessStarter>(_starter));
        _client = _host.CreateAuthenticatedClient();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _host.DisposeAsync();
        _repository.Dispose();
    }

    [Fact]
    public async Task The_repository_of_origin_on_github_is_reported()
    {
        _repository.Git("remote", "add", "origin", "git@github.com:example-org/app.git");
        var repoId = await OpenAsync();

        var response = await _client.GetFromJsonAsync<GitHubResponse>($"/api/repos/{repoId}/github", Ct);

        response!.Repository.ShouldBe(new GitHubRepositoryInfo("origin", "example-org", "app", new Uri("https://github.com/example-org/app")));
    }

    [Fact]
    public async Task A_repository_without_a_remote_on_github_has_none()
    {
        _repository.Git("remote", "add", "origin", "https://gitlab.example/example-org/app.git");
        var repoId = await OpenAsync();

        var response = await _client.GetFromJsonAsync<GitHubResponse>($"/api/repos/{repoId}/github", Ct);

        response!.Repository.ShouldBeNull();
    }

    [Fact]
    public async Task A_page_on_github_opens_in_the_browser()
    {
        using var response = await _client.PostAsJsonAsync("/api/app/open-web-page", new OpenWebPageRequest("https://github.com/example-org/app/commit/0123abc"), Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        _starter.Started.ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData("https://attacker.example/x")]
    [InlineData("file:///etc/passwd")]
    [InlineData("not a url")]
    public async Task Other_pages_are_refused(string url)
    {
        using var response = await _client.PostAsJsonAsync("/api/app/open-web-page", new OpenWebPageRequest(url), Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        problem.GetProperty("type").GetString().ShouldEndWith("/web-page-not-allowed");
        _starter.Started.ShouldBeEmpty();
    }

    private async Task<string> OpenAsync()
    {
        using var response = await _client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(_repository.Path), Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<RepositoryInfo>(Ct))!.Id;
    }
}
