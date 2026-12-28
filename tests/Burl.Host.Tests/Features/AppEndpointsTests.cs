using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Burl.Host.Features.App;
using Burl.Host.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Burl.Host.Tests.Features;

public sealed class AppEndpointsTests : IAsyncLifetime
{
    private TestBurlHost _host = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await TestBurlHost.StartAsync();
        _client = _host.CreateAuthenticatedClient();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task Browser_mode_has_no_folder_dialog()
    {
        var info = await _client.GetFromJsonAsync<AppInfoResponse>("/api/app/info", Ct);
        using var pick = await _client.PostAsync("/api/app/pick-folder", null, Ct);

        info!.CanPickFolder.ShouldBeFalse();
        info.IsOnWayland.ShouldBeFalse();
        pick.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await pick.Content.ReadFromJsonAsync<JsonElement>(Ct);
        problem.GetProperty("type").GetString().ShouldEndWith("/no-folder-dialog");
    }

    [Fact]
    public async Task Browser_mode_has_no_window_to_close()
    {
        using var report = await _client.PutAsJsonAsync("/api/app/unsaved-changes", new UnsavedChangesReport(true), Ct);
        using var close = await _client.PostAsync("/api/app/close", null, Ct);

        report.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        close.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await close.Content.ReadFromJsonAsync<JsonElement>(Ct);
        problem.GetProperty("type").GetString().ShouldEndWith("/no-window");
    }

    [Fact]
    public async Task Closing_with_unsaved_changes_asks_the_connected_ui()
    {
        using var response = await _client.GetAsync(new Uri("/api/app/events", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, Ct);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(Ct));
        (await reader.ReadLineAsync(Ct)).ShouldBe("event: ready");
        var guard = _host.Services.GetRequiredService<WindowCloseGuard>();

        using var report = await _client.PutAsJsonAsync("/api/app/unsaved-changes", new UnsavedChangesReport(true), Ct);

        guard.AllowClose().ShouldBeFalse();
        while (await reader.ReadLineAsync(Ct) is { } line && line != "event: close-requested")
        {
        }

        guard.Confirm();
        guard.AllowClose().ShouldBeTrue();
    }

    [Fact]
    public async Task A_launch_without_a_path_asks_for_the_current_directory_once()
    {
        using var first = await _client.PostAsync("/api/app/launch-requests/take", null, Ct);
        using var second = await _client.PostAsync("/api/app/launch-requests/take", null, Ct);

        (await first.Content.ReadFromJsonAsync<LaunchRequest[]>(Ct)).ShouldBe([new LaunchRequest(Environment.CurrentDirectory, IsExplicit: false)]);
        (await second.Content.ReadFromJsonAsync<LaunchRequest[]>(Ct)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Stopping_the_application_ends_the_event_stream()
    {
        using var response = await _client.GetAsync(new Uri("/api/app/events", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, Ct);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(Ct));
        (await reader.ReadLineAsync(Ct)).ShouldBe("event: ready");

        _host.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (await reader.ReadLineAsync(timeout.Token) is not null)
        {
        }
    }
}
