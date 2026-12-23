using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Burl.Host.Features.Repositories;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Host.Tests.Features;

public sealed class SharedIndexEndpointsTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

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
    public async Task Minimal_check_is_offered_until_it_is_set()
    {
        var id = await OpenAsync();
        var before = await OffersAsync(id);
        ForeignIndex.Write(_repository);
        var shared = await OffersAsync(id);

        using var set = await _client.PostAsync($"/api/repos/{id}/shared-index/minimal-check", null, Ct);

        before.ShouldBeFalse();
        shared.ShouldBeTrue();
        set.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        _repository.Git("config", "--local", "--get", "core.checkStat").ShouldBe("minimal");
        (await OffersAsync(id)).ShouldBeFalse();
    }

    [Fact]
    public async Task Minimal_check_is_not_offered_after_it_was_declined()
    {
        ForeignIndex.Write(_repository);
        var id = await OpenAsync();
        var before = await OffersAsync(id);

        using var declined = await _client.PostAsync($"/api/repos/{id}/shared-index/declined", null, Ct);
        using var again = await _client.PostAsync($"/api/repos/{id}/shared-index/declined", null, Ct);

        before.ShouldBeTrue();
        declined.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        again.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await OffersAsync(id)).ShouldBeFalse();
        _repository.TryGit("config", "--local", "--get", "core.checkStat").ExitCode.ShouldBe(1);
    }

    private async Task<string> OpenAsync()
    {
        using var response = await _client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(_repository.Path), Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<RepositoryInfo>(Json, Ct))!.Id;
    }

    private async Task<bool> OffersAsync(string repoId)
    {
        using var response = await _client.GetAsync($"/api/repos/{repoId}/shared-index", Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<SharedIndexInfo>(Json, Ct))!.OffersMinimalCheck;
    }
}
