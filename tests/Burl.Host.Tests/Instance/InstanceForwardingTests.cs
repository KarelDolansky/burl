using System.Diagnostics;
using System.Net.Http.Json;
using System.Net.Sockets;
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

        await ForwardAsync(new LaunchRequest(path, IsExplicit: true));

        (await TakeAsync()).ShouldBe([new LaunchRequest(path, IsExplicit: true)]);
    }

    [Fact]
    public async Task A_forwarded_launch_notifies_the_UI()
    {
        using var response = await _client.GetAsync(new Uri("/api/app/events", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, Ct);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(Ct));
        await ReadUntilAsync(reader, "event: ready");

        await ForwardAsync(new LaunchRequest(Path.GetTempPath(), IsExplicit: false));

        await ReadUntilAsync(reader, "event: launch-requested");
    }

    [Fact]
    public async Task A_forwarded_history_launch_keeps_its_target()
    {
        var path = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "some-repository"));
        var commit = new string('a', 40);
        await TakeAsync();

        await ForwardAsync(new LaunchRequest(path, IsExplicit: true, History: new HistoryTarget(["main..topic"], ["src"], commit)));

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

        await ForwardAsync(new LaunchRequest(path, IsExplicit: true, Files: files));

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
        await using var stream = await ConnectAsync();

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
            () => ForwardAsync(new LaunchRequest("relative/path", IsExplicit: true)));

        exception.Message.ShouldContain("not absolute");
        (await TakeAsync()).ShouldNotContain(r => r.Path == "relative/path");
    }

    [Theory]
    [InlineData("ssh://git.example.com/work/repo.git")]
    [InlineData("alice@git.example.com:work/repo.git")]
    public async Task A_repository_on_a_server_is_forwarded(string location)
    {
        await TakeAsync();

        await ForwardAsync(new LaunchRequest(location, IsExplicit: true));

        (await TakeAsync()).ShouldHaveSingleItem().Path.ShouldBe(location);
    }

    [Fact]
    public async Task A_launch_with_many_paths_is_forwarded()
    {
        var path = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "some-repository"));
        string[] paths = [.. Enumerable.Range(0, 20_000).Select(number => $"docs/žluťoučký/{number}.md")];
        await TakeAsync();

        await ForwardAsync(new LaunchRequest(path, IsExplicit: true, History: new HistoryTarget(["HEAD"], paths, null)));

        (await TakeAsync()).ShouldHaveSingleItem().History!.Paths.ShouldBe(paths);
    }

    [Fact]
    public async Task A_message_that_is_no_launch_is_refused()
    {
        await using var stream = await ConnectAsync();

        await stream.WriteAsync("hello\n"u8.ToArray(), Ct);

        var response = await InstanceProtocol.ReadAsync<ForwardResponse>(stream, Ct);
        response.Accepted.ShouldBeFalse();
        response.Error.ShouldNotBeNull().ShouldContain("not valid JSON");
    }

    [Fact]
    public async Task An_instance_that_does_not_listen_is_given_up_after_the_timeout()
    {
        var missing = InstanceEndpoint.For(Path.Combine(Path.GetTempPath(), $"burl-missing-{Guid.NewGuid():N}"));
        using var later = LaterLaunch();

        var exception = await Should.ThrowAsync<InstanceUnavailableException>(
            () => new LaunchForwarder(later, missing).TryForwardAsync(new LaunchRequest(Path.GetTempPath(), IsExplicit: true), TimeSpan.FromMilliseconds(300), Ct));

        exception.Message.ShouldContain("did not answer");
    }

    [Fact]
    public async Task A_launch_whose_answer_was_lost_is_sent_again_with_the_same_id()
    {
        var directory = Directory.CreateTempSubdirectory("burl-instance-");
        var endpoint = InstanceEndpoint.For(directory.FullName);
        using var later = LaterLaunch();
        ForwardRequest first;
        ForwardRequest second;
        bool taken;
        using (var listener = endpoint.Listen())
        {
            var forwarding = new LaunchForwarder(later, endpoint).TryForwardAsync(new LaunchRequest(Path.GetTempPath(), IsExplicit: true), Timeout, Ct);
            await using (var lost = await listener.AcceptAsync(Ct))
            {
                first = await InstanceProtocol.ReadAsync<ForwardRequest>(lost, Ct);
            }

            await using var client = await listener.AcceptAsync(Ct);
            second = await InstanceProtocol.ReadAsync<ForwardRequest>(client, Ct);
            await InstanceProtocol.WriteAsync(client, new ForwardResponse(true, null), Ct);
            taken = await forwarding;
        }

        directory.Delete(recursive: true);
        taken.ShouldBeTrue();
        first.Id.ShouldNotBeNull();
        second.Id.ShouldBe(first.Id);
    }

    [Fact]
    public async Task A_launch_that_is_sent_again_is_opened_once()
    {
        var path = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "some-repository"));
        var request = new ForwardRequest(InstanceProtocol.MinVersion, new LaunchRequest(path, IsExplicit: true), Guid.NewGuid());
        await TakeAsync();

        for (var sending = 0; sending < 2; sending++)
        {
            await using var stream = await ConnectAsync();
            await InstanceProtocol.WriteAsync(stream, request, Ct);
            (await InstanceProtocol.ReadAsync<ForwardResponse>(stream, Ct)).Accepted.ShouldBeTrue();
        }

        (await TakeAsync()).ShouldHaveSingleItem().Path.ShouldBe(path);
    }

    [Fact]
    public async Task A_launch_takes_the_place_of_an_instance_that_ends_without_an_answer()
    {
        var missing = InstanceEndpoint.For(Path.Combine(Path.GetTempPath(), $"burl-missing-{Guid.NewGuid():N}"));
        using var later = LaterLaunch();

        var forwarding = new LaunchForwarder(later, missing).TryForwardAsync(new LaunchRequest(Path.GetTempPath(), IsExplicit: true), Timeout, Ct);
        _host.Services.GetRequiredService<SingleInstance>().Release();

        (await forwarding).ShouldBeFalse();
        later.Role.ShouldBe(InstanceRole.Primary);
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
            using var next = LaterLaunch();
            return next.Claim() == InstanceRole.Primary;
        }
    }

    private SingleInstance LaterLaunch() =>
        new(_host.Services.GetRequiredService<AppPaths>(), new LaunchOptions(Browser: true, Port: null, SmokeTest: false));

    /// <summary>The host is started before its instance server listens; a launch tries again in the meantime too.</summary>
    private async Task<Stream> ConnectAsync()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(Timeout);
        while (true)
        {
            try
            {
                return await Endpoint.ConnectAsync(deadline.Token);
            }
            catch (Exception e) when (e is SocketException or TimeoutException)
            {
                await Task.Delay(20, deadline.Token);
            }
        }
    }

    private async Task ForwardAsync(LaunchRequest launch)
    {
        using var later = LaterLaunch();
        (await new LaunchForwarder(later, Endpoint).TryForwardAsync(launch, Timeout, Ct)).ShouldBeTrue();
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
