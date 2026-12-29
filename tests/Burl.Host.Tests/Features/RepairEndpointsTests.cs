using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Burl.Core.Repair;
using Burl.Host.Features.Repositories;
using Burl.Host.Hosting;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Burl.Host.Tests.Features;

public sealed class RepairEndpointsTests : IAsyncLifetime
{
    private readonly TestRepository _repository = TestRepository.Create();
    private TestBurlHost _host = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Head => Path.Combine(_repository.GitDirectory, "HEAD");

    private string Index => Path.Combine(_repository.GitDirectory, "index");

    public async ValueTask InitializeAsync()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Initial");
        _host = await TestBurlHost.StartAsync(new Dictionary<string, string?> { ["Burl:Git:IndexLockWait"] = "00:00:00.050" });
        _client = _host.CreateAuthenticatedClient();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _host.DisposeAsync();
        _repository.Dispose();
    }

    [Fact]
    public async Task Repair_restores_what_the_inspection_found_and_can_be_undone()
    {
        var id = await OpenAsync();
        var blob = _repository.Git("rev-parse", "HEAD:a.txt");
        _repository.DamageObject(blob, ObjectDamage.Empty);
        TestRepository.DamageFile(Index, ObjectDamage.Zeros);
        var damaged = await File.ReadAllBytesAsync(Index, Ct);

        using (var status = await _client.GetAsync($"/api/repos/{id}/status", Ct))
        {
            (await ProblemTypeAsync(status, HttpStatusCode.Conflict)).ShouldBe("index-damaged");
        }

        var plan = await _client.GetFromJsonAsync<JsonElement>($"/api/repos/{id}/repair", Ct);
        plan.GetProperty("index").GetString().ShouldBe("Repairable");
        var broken = plan.GetProperty("objects").EnumerateArray().ShouldHaveSingleItem();
        broken.GetProperty("id").GetString().ShouldBe(blob);
        broken.GetProperty("kind").GetString().ShouldBe("File");
        broken.GetProperty("source").GetString().ShouldBe("WorkingTree");

        using var repaired = await _client.PostAsJsonAsync($"/api/repos/{id}/repair", new RepairRequest(Index: true, [blob]), Ct);
        repaired.StatusCode.ShouldBe(HttpStatusCode.OK, await repaired.Content.ReadAsStringAsync(Ct));
        var result = await repaired.Content.ReadFromJsonAsync<JsonElement>(Ct);
        result.GetProperty("isIndexRepaired").GetBoolean().ShouldBeTrue();
        result.GetProperty("restored").GetArrayLength().ShouldBe(1);
        result.GetProperty("lost").GetArrayLength().ShouldBe(0);
        _repository.Git("status", "--porcelain").ShouldBeEmpty();
        var check = await (await _client.PostAsync($"/api/repos/{id}/repair/check", null, Ct)).Content.ReadFromJsonAsync<RepositoryCheck>(Ct);
        check!.IsWhole.ShouldBeTrue();

        var undo = new UndoRepairRequest(result.GetProperty("id").GetString()!);
        using (var undone = await _client.PostAsJsonAsync($"/api/repos/{id}/repair/undo", undo, Ct))
        {
            undone.StatusCode.ShouldBe(HttpStatusCode.NoContent, await undone.Content.ReadAsStringAsync(Ct));
        }

        (await File.ReadAllBytesAsync(Index, Ct)).ShouldBe(damaged);
        using var again = await _client.PostAsJsonAsync($"/api/repos/{id}/repair/undo", undo, Ct);
        (await ProblemTypeAsync(again, HttpStatusCode.Conflict)).ShouldBe("repair-undo-conflict");
        using var unknown = await _client.PostAsJsonAsync($"/api/repos/{id}/repair/undo", new UndoRepairRequest("unknown"), Ct);
        (await ProblemTypeAsync(unknown, HttpStatusCode.NotFound)).ShouldBe("repair-not-found");
    }

    [Fact]
    public async Task Repair_is_refused_when_something_else_is_damaged()
    {
        var id = await OpenAsync();
        _repository.DamageObject(_repository.Git("rev-parse", "HEAD:a.txt"), ObjectDamage.Empty);

        using var response = await _client.PostAsJsonAsync($"/api/repos/{id}/repair", new RepairRequest(Index: false, []), Ct);

        (await ProblemTypeAsync(response, HttpStatusCode.Conflict)).ShouldBe("repair-outdated");
    }

    [Fact]
    public async Task Repair_is_refused_when_the_damaged_files_cannot_be_kept()
    {
        var id = await OpenAsync();
        var blob = _repository.Git("rev-parse", "HEAD:a.txt");
        _repository.DamageObject(blob, ObjectDamage.Zeros);
        await File.WriteAllTextAsync(_host.Services.GetRequiredService<AppPaths>().RepairDirectory, string.Empty, Ct);

        using var response = await _client.PostAsJsonAsync($"/api/repos/{id}/repair", new RepairRequest(Index: false, [blob]), Ct);

        (await ProblemTypeAsync(response, HttpStatusCode.Conflict)).ShouldBe("damaged-files-not-copied");
        File.Exists(_repository.ObjectFile(blob)).ShouldBeTrue();
    }

    [Fact]
    public async Task Head_can_be_repaired_before_the_repository_opens()
    {
        Assert.SkipUnless(_repository.HasRefFiles, "There is nothing to choose.");
        _repository.Git("branch", "other");
        TestRepository.DamageFile(Head, ObjectDamage.Empty);
        using (var opened = await _client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(_repository.Path), Ct))
        {
            opened.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            var problem = await opened.Content.ReadFromJsonAsync<JsonElement>(Ct);
            problem.GetProperty("type").GetString().ShouldEndWith("head-damaged");
            problem.GetProperty("repositoryPath").GetString().ShouldBe(_repository.Path);
            var choices = problem.GetProperty("choices");
            choices.GetProperty("branch").GetString().ShouldBe("main");
            choices.GetProperty("branches").EnumerateArray().Select(branch => branch.GetString()).ShouldBe(["main", "other"]);
        }

        using (var refused = await _client.PostAsJsonAsync("/api/repos/repair-head", new RepairHeadRequest(_repository.Path, "unknown", null), Ct))
        {
            (await ProblemTypeAsync(refused, HttpStatusCode.Conflict)).ShouldBe("repair-outdated");
        }

        using var repaired = await _client.PostAsJsonAsync("/api/repos/repair-head", new RepairHeadRequest(_repository.Path, "main", null), Ct);
        repaired.StatusCode.ShouldBe(HttpStatusCode.OK, await repaired.Content.ReadAsStringAsync(Ct));
        var repair = await repaired.Content.ReadFromJsonAsync<HeadRepaired>(Ct);
        var id = await OpenAsync();
        using var undone = await _client.PostAsJsonAsync($"/api/repos/{id}/repair/undo", new UndoRepairRequest(repair!.Id), Ct);
        undone.StatusCode.ShouldBe(HttpStatusCode.NoContent, await undone.Content.ReadAsStringAsync(Ct));
        new FileInfo(Head).Length.ShouldBe(0);
        foreach (var read in new[] { "status", "repair" })
        {
            using var response = await _client.GetAsync($"/api/repos/{id}/{read}", Ct);
            (await ProblemTypeAsync(response, HttpStatusCode.Conflict)).ShouldBe("head-damaged");
        }
    }

    [Theory]
    [InlineData(ObjectDamage.Empty)]
    [InlineData(ObjectDamage.Zeros)]
    [InlineData(ObjectDamage.Half)]
    public async Task A_read_of_a_damaged_commit_says_that_the_repository_is_damaged(ObjectDamage damage)
    {
        _repository.WriteFile("a.txt", "b\n").Commit("Second");
        var id = await OpenAsync();
        _repository.DamageObject(_repository.Git("rev-parse", "HEAD~1"), damage);

        using var response = await _client.GetAsync($"/api/repos/{id}/log", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("isDamaged").GetBoolean().ShouldBeTrue();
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
