using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Burl.Host.Features.Editor;
using Burl.Host.Features.Repositories;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Host.Tests.Features;

/// <summary>
/// A repository on a server, reached through the stand-in for the OpenSSH client (tests/Burl.FakeSsh), which runs the
/// remote commands with a local sh. The server is a POSIX system; Git for Windows reports Windows paths, so the tests
/// that open a repository run outside Windows.
/// </summary>
public sealed class RemoteRepositoryEndpointsTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly TestRepository _repository = TestRepository.Create();
    private TestBurlHost _host = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string FakeSsh => Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Burl.FakeSsh.exe" : "Burl.FakeSsh");

    private string Url => "ssh://server.test" + _repository.Path;

    public async ValueTask InitializeAsync()
    {
        _repository.WriteFile("a.txt", "one\n");
        _repository.Commit("Initial");
        _host = await TestBurlHost.StartAsync(new Dictionary<string, string?>
        {
            ["Burl:Ssh:Program"] = FakeSsh,
            ["Burl:Ssh:ShareConnections"] = "false",
        });
        _client = _host.CreateAuthenticatedClient();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _host.DisposeAsync();
        _repository.Dispose();
    }

    [Fact]
    public async Task Open_returns_the_url_and_the_server_and_never_allows_writes()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in server needs a POSIX git.");

        var repository = await OpenAsync($"server.test:{_repository.Path}");

        repository.Location.ShouldBe(Url);
        repository.Remote.ShouldBe("server.test");
        repository.WorkingTree.ShouldBe(_repository.Path);
        repository.Trust.AllowsWrites.ShouldBeFalse();
    }

    [Fact]
    public async Task Writes_are_refused_as_read_only()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in server needs a POSIX git.");
        _repository.WriteFile("a.txt", "two\n");
        var repository = await OpenAsync(Url);

        using var response = await _client.PostAsJsonAsync($"/api/repos/{repository.Id}/stage", new PathsRequest(["a.txt"]), Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ProblemTypeAsync(response)).ShouldEndWith("/remote-read-only");
        _repository.Git("diff", "--cached", "--name-only").ShouldBeEmpty();
    }

    [Fact]
    public async Task Opening_a_file_in_the_editor_is_refused()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in server needs a POSIX git.");
        var repository = await OpenAsync(Url);

        using var response = await _client.PostAsJsonAsync($"/api/repos/{repository.Id}/open-in-editor", new OpenInEditorRequest("a.txt", null), Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ProblemTypeAsync(response)).ShouldEndWith("/not-on-this-computer");
    }

    [Fact]
    public async Task A_refused_ssh_login_is_a_bad_gateway_that_names_the_host_and_the_cause()
    {
        using var response = await _client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest("denied.example:/srv/repo"), Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadGateway);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        problem.RootElement.GetProperty("type").GetString().ShouldEndWith("/ssh-failed");
        problem.RootElement.GetProperty("host").GetString().ShouldBe("denied.example");
        problem.RootElement.GetProperty("failure").GetString().ShouldBe("Authentication");
    }

    private static async Task<string?> ProblemTypeAsync(HttpResponseMessage response)
    {
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return problem.RootElement.GetProperty("type").GetString();
    }

    private async Task<RepositoryInfo> OpenAsync(string location)
    {
        using var response = await _client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(location), Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<RepositoryInfo>(Json, Ct))!;
    }
}
