using System.Net.Http.Json;
using Burl.Host.Features.App;
using Burl.Host.Hosting;
using Burl.Host.Instance;
using Burl.Host.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Burl.Host.Tests.Instance;

/// <summary>A later launch forwarded over the instance socket to a running host.</summary>
public sealed class InstanceForwardingTests : IAsyncLifetime
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private TestBurlHost _host = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string SocketPath => _host.Services.GetRequiredService<AppPaths>().InstanceSocketFile;

    public async ValueTask InitializeAsync()
    {
        _host = await TestBurlHost.StartAsync(claimInstance: true);
        _client = _host.CreateAuthenticatedClient();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task A_forwarded_launch_is_queued_for_the_UI()
    {
        var path = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "some-repository"));
        await TakeAsync();

        await InstanceClient.ForwardAsync(SocketPath, new LaunchRequest(path, IsExplicit: true), Timeout, Ct);

        (await TakeAsync()).ShouldBe([new LaunchRequest(path, IsExplicit: true)]);
    }

    [Fact]
    public async Task A_forwarded_launch_notifies_the_UI()
    {
        using var response = await _client.GetAsync(new Uri("/api/app/events", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, Ct);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(Ct));
        await ReadUntilAsync(reader, "event: ready");

        await InstanceClient.ForwardAsync(SocketPath, new LaunchRequest(Path.GetTempPath(), IsExplicit: false), Timeout, Ct);

        await ReadUntilAsync(reader, "event: launch-requested");
    }

    [Fact]
    public async Task A_relative_path_is_refused()
    {
        var exception = await Should.ThrowAsync<InstanceUnavailableException>(
            () => InstanceClient.ForwardAsync(SocketPath, new LaunchRequest("relative/path", IsExplicit: true), Timeout, Ct));

        exception.Message.ShouldContain("not absolute");
        (await TakeAsync()).ShouldNotContain(r => r.Path == "relative/path");
    }

    [Fact]
    public async Task Without_a_running_instance_forwarding_gives_up_after_the_timeout()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"burl-missing-{Guid.NewGuid():N}.sock");

        var exception = await Should.ThrowAsync<InstanceUnavailableException>(
            () => InstanceClient.ForwardAsync(missing, new LaunchRequest(Path.GetTempPath(), IsExplicit: true), TimeSpan.FromMilliseconds(300), Ct));

        exception.Message.ShouldContain("did not answer");
    }

    private async Task<List<LaunchRequest>> TakeAsync()
    {
        using var response = await _client.PostAsync(new Uri("/api/app/launch-requests/take", UriKind.Relative), null, Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<List<LaunchRequest>>(Ct))!;
    }

    private static async Task ReadUntilAsync(StreamReader reader, string expectedLine)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(Timeout);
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
