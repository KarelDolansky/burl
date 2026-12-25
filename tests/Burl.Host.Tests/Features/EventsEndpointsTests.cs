using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Burl.Core.Watching;
using Burl.Host.Features.Repositories;
using Burl.Host.Tests.Infrastructure;
using Burl.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Burl.Host.Tests.Features;

public sealed class EventsEndpointsTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private static readonly TimeSpan EventTimeout = TimeSpan.FromSeconds(10);

    private readonly TestRepository _repository = TestRepository.Create();
    private TestBurlHost _host = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _repository.WriteFile("src/a.txt", "one\n");
        _repository.Commit("Initial");
        _host = await TestBurlHost.StartAsync(new Dictionary<string, string?> { ["Burl:Watcher:Debounce"] = "00:00:00.050" });
        _client = _host.CreateAuthenticatedClient();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _host.DisposeAsync();
        _repository.Dispose();
    }

    [Fact]
    public async Task Events_report_a_changed_file_as_status_changed()
    {
        var repoId = await OpenAsync();
        using var response = await SubscribeAsync(repoId);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.ShouldBe("text/event-stream");
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(Ct));
        await ReadUntilAsync(reader, "event: ready");

        _repository.WriteFile("src/a.txt", "two\n");

        await ReadUntilAsync(reader, "event: status-changed");
    }

    [Fact]
    public async Task Events_report_a_branch_switch_as_head_changed()
    {
        var repoId = await OpenAsync();
        using var response = await SubscribeAsync(repoId);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(Ct));
        await ReadUntilAsync(reader, "event: ready");

        _repository.Git("switch", "--quiet", "-c", "topic");

        await ReadUntilAsync(reader, "event: head-changed");
    }

    [Fact]
    public async Task Events_say_after_a_repository_was_opened_again_that_it_is_still_not_watched()
    {
        await using var host = await TestBurlHost.StartAsync(
            new Dictionary<string, string?> { ["Burl:Watcher:PollInterval"] = "00:00:00.050" },
            services: services => services.AddSingleton<IDirectoryWatching, NoWatching>());
        using var client = host.CreateAuthenticatedClient();
        using var opened = await client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(_repository.Path), Ct);
        var repository = await opened.Content.ReadFromJsonAsync<RepositoryInfo>(Json, Ct);
        using var response = await client.GetAsync(new Uri($"/api/repos/{repository!.Id}/events", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, Ct);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(Ct));
        await ReadUntilAsync(reader, "event: watch-failed");

        _repository.Git("config", "core.fsmonitor", "hook-command");

        await ReadUntilAsync(reader, "event: repository-reopened");
        await ReadUntilAsync(reader, "event: watch-failed");
    }

    [Fact]
    public async Task Closing_the_repository_ends_its_event_stream()
    {
        var repoId = await OpenAsync();
        using var response = await SubscribeAsync(repoId);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(Ct));

        using var closed = await _client.DeleteAsync(new Uri($"/api/repos/{repoId}", UriKind.Relative), Ct);
        closed.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(EventTimeout);
        while (await reader.ReadLineAsync(timeout.Token) is not null)
        {
        }
    }

    [Fact]
    public async Task Stopping_the_application_ends_the_event_stream()
    {
        var repoId = await OpenAsync();
        using var response = await SubscribeAsync(repoId);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(Ct));
        await ReadUntilAsync(reader, "event: ready");

        _host.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(EventTimeout);
        while (await reader.ReadLineAsync(timeout.Token) is not null)
        {
        }
    }

    [Fact]
    public async Task Events_of_an_unknown_repository_are_not_found()
    {
        using var response = await _client.GetAsync(new Uri("/api/repos/0000000000000000/events", UriKind.Relative), Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Events_require_the_session_token()
    {
        var repoId = await OpenAsync();
        using var anonymous = _host.CreateClient();

        using var response = await anonymous.GetAsync(new Uri($"/api/repos/{repoId}/events", UriKind.Relative), Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private async Task<string> OpenAsync()
    {
        using var response = await _client.PostAsJsonAsync("/api/repos/open", new OpenRepositoryRequest(_repository.Path), Ct);
        response.EnsureSuccessStatusCode();
        var repository = await response.Content.ReadFromJsonAsync<RepositoryInfo>(Json, Ct);
        return repository!.Id;
    }

    private Task<HttpResponseMessage> SubscribeAsync(string repoId) =>
        _client.GetAsync(new Uri($"/api/repos/{repoId}/events", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, Ct);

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

    /// <summary>A system without file-system events.</summary>
    private sealed class NoWatching : IDirectoryWatching
    {
        public FileSystemWatcher Create(string directory) => throw new IOException("no events here");

        public string? ReadKernelSetting(string setting) => null;
    }
}
