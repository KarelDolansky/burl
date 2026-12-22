using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Burl.Core.Compare;
using Burl.Host.Cli;
using Burl.Host.Features.App;
using Burl.Host.Hosting;
using Burl.Host.Instance;
using Burl.Host.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Burl.Host.Tests.Instance;

/// <summary>A later launch forwarded over the instance socket to a running host.</summary>
public sealed class InstanceForwardingTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private TestBurlHost _host = null!;
    private HttpClient _client = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private InstanceEndpoint Endpoint => _host.Services.GetRequiredService<InstanceEndpoint>();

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

        await InstanceClient.ForwardAsync(Endpoint, new LaunchRequest(path, IsExplicit: true), Timeout, Ct);

        (await TakeAsync()).ShouldBe([new LaunchRequest(path, IsExplicit: true)]);
    }

    [Fact]
    public async Task A_forwarded_launch_notifies_the_UI()
    {
        using var response = await _client.GetAsync(new Uri("/api/app/events", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, Ct);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(Ct));
        await ReadUntilAsync(reader, "event: ready");

        await InstanceClient.ForwardAsync(Endpoint, new LaunchRequest(Path.GetTempPath(), IsExplicit: false), Timeout, Ct);

        await ReadUntilAsync(reader, "event: launch-requested");
    }

    [Fact]
    public async Task A_forwarded_history_launch_keeps_its_target()
    {
        var path = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "some-repository"));
        var commit = new string('a', 40);
        await TakeAsync();

        await InstanceClient.ForwardAsync(
            Endpoint,
            new LaunchRequest(path, IsExplicit: true, History: new HistoryTarget(["main..topic"], ["src"], commit)),
            Timeout,
            Ct);

        var taken = (await TakeAsync()).ShouldHaveSingleItem();
        taken.History.ShouldNotBeNull();
        taken.History.Revisions.ShouldBe(["main..topic"]);
        taken.History.Paths.ShouldBe(["src"]);
        taken.History.Commit.ShouldBe(commit);
    }

    [Fact]
    public async Task A_files_target_survives_forwarding()
    {
        var path = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "some-repository"));
        var files = new FilesTarget(new string('b', 40), "src/app.ts", FilesPanel.LineHistory, 3, 7);
        await TakeAsync();

        await InstanceClient.ForwardAsync(Endpoint, new LaunchRequest(path, IsExplicit: true, Files: files), Timeout, Ct);

        (await TakeAsync()).ShouldHaveSingleItem().Files.ShouldBe(files);
    }

    [Fact]
    public void A_launch_is_sent_with_the_oldest_protocol_that_carries_it()
    {
        InstanceProtocol.VersionOf(new LaunchRequest(Path.GetTempPath(), IsExplicit: true)).ShouldBe(InstanceProtocol.MinVersion);
        InstanceProtocol.VersionOf(new LaunchRequest(Path.GetTempPath(), IsExplicit: true, History: new HistoryTarget(["HEAD"], [], null)))
            .ShouldBe(2);
        InstanceProtocol.VersionOf(new LaunchRequest(Path.GetTempPath(), IsExplicit: true, Files: new FilesTarget(null, "a.txt", FilesPanel.Annotate, null, null)))
            .ShouldBe(3);
        InstanceProtocol.VersionOf(new LaunchRequest(Path.GetTempPath(), IsExplicit: true, Compare: new CompareTarget("main", "HEAD", CompareMode.ThreeDot)))
            .ShouldBe(InstanceProtocol.Version);
    }

    [Theory]
    [InlineData(InstanceProtocol.MinVersion, true)]
    [InlineData(InstanceProtocol.Version, true)]
    [InlineData(InstanceProtocol.Version + 1, false)]
    [InlineData(InstanceProtocol.MinVersion - 1, false)]
    public async Task The_running_instance_takes_the_protocols_it_speaks(int version, bool accepted)
    {
        var path = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "some-repository"));
        await using var stream = await Endpoint.ConnectAsync(Ct);

        await InstanceProtocol.WriteAsync(stream, new ForwardRequest(version, new LaunchRequest(path, IsExplicit: true)), Ct);
        var response = await InstanceProtocol.ReadAsync<ForwardResponse>(stream, Ct);

        response.Accepted.ShouldBe(accepted);
        if (!accepted)
        {
            response.Error.ShouldNotBeNull().ShouldContain($"not {version}");
        }
    }

    [Fact]
    public async Task A_relative_path_is_refused()
    {
        var exception = await Should.ThrowAsync<InstanceUnavailableException>(
            () => InstanceClient.ForwardAsync(Endpoint, new LaunchRequest("relative/path", IsExplicit: true), Timeout, Ct));

        exception.Message.ShouldContain("not absolute");
        (await TakeAsync()).ShouldNotContain(r => r.Path == "relative/path");
    }

    [Fact]
    public async Task Without_a_running_instance_forwarding_gives_up_after_the_timeout()
    {
        var missing = InstanceEndpoint.For(Path.Combine(Path.GetTempPath(), $"burl-missing-{Guid.NewGuid():N}"));

        var exception = await Should.ThrowAsync<InstanceUnavailableException>(
            () => InstanceClient.ForwardAsync(missing, new LaunchRequest(Path.GetTempPath(), IsExplicit: true), TimeSpan.FromMilliseconds(300), Ct));

        exception.Message.ShouldContain("did not answer");
    }

    [Fact]
    public async Task A_stopping_instance_lets_the_next_launch_start_its_own()
    {
        _host.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();

        var waiting = Stopwatch.StartNew();
        while (!ClaimNext())
        {
            waiting.Elapsed.ShouldBeLessThan(Timeout);
            await Task.Delay(TimeSpan.FromMilliseconds(20), Ct);
        }

        bool ClaimNext()
        {
            using var next = new SingleInstance(_host.Services.GetRequiredService<AppPaths>(), new LaunchOptions(Browser: true, Port: null, SmokeTest: false), NullLogger<SingleInstance>.Instance);
            return next.Claim() == InstanceRole.Primary;
        }
    }

    private async Task<List<LaunchRequest>> TakeAsync()
    {
        using var response = await _client.PostAsync(new Uri("/api/app/launch-requests/take", UriKind.Relative), null, Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<List<LaunchRequest>>(Json, Ct))!;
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
