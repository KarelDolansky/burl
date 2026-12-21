using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Burl.Host.Features.Repositories;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;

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

        await ExpectNoContentAsync($"/api/repos/{id}/branches", new CreateBranchRequest("topic", _first, true));
        _repository.Git("symbolic-ref", "--short", "HEAD").ShouldBe("topic");

        await ExpectNoContentAsync($"/api/repos/{id}/branches/switch", new SwitchBranchRequest("main"));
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
        }

        using (var refused = await _client.PostAsJsonAsync($"/api/repos/{id}/branches/switch", new SwitchBranchRequest("older"), Ct))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(Ct);
            problem.GetProperty("type").GetString().ShouldEndWith("/git-refused");
            problem.GetProperty("output").GetString().ShouldNotBeNull().ShouldContain("a.txt");
        }

        using var invalid = await _client.PostAsJsonAsync($"/api/repos/{id}/branches", new CreateBranchRequest("bad name", _first, null), Ct);
        invalid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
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
