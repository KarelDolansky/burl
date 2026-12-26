using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Burl.Core.Content;
using Burl.Core.Trust;
using Burl.Host.Features.Repositories;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Host.Tests.Features;

/// <summary>A repository whose config or directory changes while it is open.</summary>
public sealed class ReplacedRepositoryTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private static readonly TimeSpan EventTimeout = TimeSpan.FromSeconds(30);

    private readonly TestRepository _repository = TestRepository.Create();
    private TestBurlHost _host = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _repository.WriteFile("a.txt", "first\n");
        _repository.Commit("First");
        _host = await TestBurlHost.StartAsync(new Dictionary<string, string?>
        {
            ["Burl:Watcher:Debounce"] = "00:00:00.050",
            ["Burl:Watcher:PollInterval"] = "00:00:00.200",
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
    public async Task A_repository_created_again_is_read_instead_of_the_deleted_one()
    {
        var id = (await OpenAsync()).Id;
        (await ReadAtHeadAsync(id)).Text.ShouldBe("first\n");

        CreateAgain("second\n");

        (await ReadAtHeadAsync(id)).Text.ShouldBe("second\n");
        (await OpenAsync()).Id.ShouldBe(id);
    }

    [Fact]
    public async Task A_repository_created_again_reports_its_changes()
    {
        var id = (await OpenAsync()).Id;
        using var response = await _client.GetAsync(new Uri($"/api/repos/{id}/events", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, Ct);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(Ct));
        await ReadUntilAsync(reader, "event: ready");

        CreateAgain("second\n");
        await ReadUntilAsync(reader, "event: repository-reopened");

        _repository.WriteFile("a.txt", "changed\n");
        await ReadUntilAsync(reader, "event: status-changed");
    }

    [Fact]
    public async Task A_program_added_to_the_config_restricts_the_open_repository()
    {
        var id = (await OpenAsync()).Id;
        (await GetAsync<TrustInfo>($"/api/repos/{id}/trust")).IsRestricted.ShouldBeFalse();

        _repository.Git("config", "core.fsmonitor", "a-program");

        var trust = await GetAsync<TrustInfo>($"/api/repos/{id}/trust");
        trust.IsRestricted.ShouldBeTrue();
        trust.CommandSettings.ShouldHaveSingleItem().Key.ShouldBe("core.fsmonitor");
    }

    [Fact]
    public async Task A_deleted_repository_is_reported_and_can_be_closed()
    {
        var id = (await OpenAsync()).Id;
        TestDirectory.Delete(_repository.GitDirectory);

        using var status = await _client.GetAsync(new Uri($"/api/repos/{id}/status", UriKind.Relative), Ct);
        using var events = await _client.GetAsync(new Uri($"/api/repos/{id}/events", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, Ct);
        using var closed = await _client.DeleteAsync(new Uri($"/api/repos/{id}", UriKind.Relative), Ct);

        status.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await status.Content.ReadAsStringAsync(Ct)).ShouldContain("not-a-repository");
        events.StatusCode.ShouldBe(HttpStatusCode.OK);
        closed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task A_damaged_head_is_reported_until_it_is_repaired()
    {
        var id = (await OpenAsync()).Id;
        var head = Path.Combine(_repository.GitDirectory, "HEAD");
        var content = await File.ReadAllTextAsync(head, Ct);
        await File.WriteAllTextAsync(head, string.Empty, Ct);

        using var status = await _client.GetAsync(new Uri($"/api/repos/{id}/status", UriKind.Relative), Ct);
        await File.WriteAllTextAsync(head, content, Ct);
        using var repaired = await _client.GetAsync(new Uri($"/api/repos/{id}/status", UriKind.Relative), Ct);

        status.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await status.Content.ReadAsStringAsync(Ct)).ShouldContain("ref: refs/heads/");
        repaired.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    private void CreateAgain(string content)
    {
        _repository.Recreate();
        _repository.WriteFile("a.txt", content);
        _repository.Commit("Again");
    }

    private async Task<RepositoryInfo> OpenAsync()
    {
        using var response = await _client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(_repository.Path), Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<RepositoryInfo>(Json, Ct)).ShouldNotBeNull();
    }

    private Task<FileContent> ReadAtHeadAsync(string id) => GetAsync<FileContent>($"/api/repos/{id}/file?rev=HEAD&path=a.txt");

    private async Task<T> GetAsync<T>(string url)
        where T : class
    {
        using var response = await _client.GetAsync(new Uri(url, UriKind.Relative), Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<T>(Json, Ct)).ShouldNotBeNull();
    }

    private static async Task ReadUntilAsync(StreamReader reader, string expectedLine)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(EventTimeout);
        while (await reader.ReadLineAsync(timeout.Token) is { } line)
        {
            if (line == expectedLine)
            {
                return;
            }
        }

        throw new ShouldAssertException($"The event stream ended before '{expectedLine}'.");
    }
}
