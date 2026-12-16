using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Burl.Host.Features.App;
using Burl.Host.Tests.Infrastructure;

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
        pick.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await pick.Content.ReadFromJsonAsync<JsonElement>(Ct);
        problem.GetProperty("type").GetString().ShouldEndWith("/no-folder-dialog");
    }

    [Fact]
    public async Task A_launch_without_a_path_asks_for_the_current_directory_once()
    {
        using var first = await _client.PostAsync("/api/app/launch-requests/take", null, Ct);
        using var second = await _client.PostAsync("/api/app/launch-requests/take", null, Ct);

        (await first.Content.ReadFromJsonAsync<LaunchRequest[]>(Ct)).ShouldBe([new LaunchRequest(Environment.CurrentDirectory, IsExplicit: false)]);
        (await second.Content.ReadFromJsonAsync<LaunchRequest[]>(Ct)).ShouldBeEmpty();
    }
}
