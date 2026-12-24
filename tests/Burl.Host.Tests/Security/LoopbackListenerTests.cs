using System.Net;
using System.Net.Sockets;
using Burl.Host.Cli;
using Burl.Host.Hosting;
using Burl.Host.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Xunit;

namespace Burl.Host.Tests.Security;

public sealed class LoopbackListenerTests : IDisposable
{
    private static readonly LaunchOptions AnyPort = new(Browser: true, Port: null, SmokeTest: false);

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("burl-listener-tests-");

    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public async Task A_request_sent_before_the_server_has_started_is_answered_once_it_has()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var app = BurlApplication.Build(AnyPort, configure: builder => builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [AppPaths.StateDirectoryKey] = _directory.FullName,
            [AppPaths.ConfigDirectoryKey] = Path.Combine(_directory.FullName, "config"),
        }));
        app.Services.GetRequiredService<LoopbackListener>().Open();
        using var client = new HttpClient();

        var answer = client.GetAsync(app.Services.GetRequiredService<StartUrlFactory>().Create(), cancellationToken);
        await Task.WhenAny(answer, Task.Delay(100, cancellationToken));
        answer.IsCompleted.ShouldBeFalse();
        await app.StartAsync(cancellationToken);

        (await answer).RequestMessage!.RequestUri!.AbsolutePath.ShouldBe("/");
        await app.StopAsync(cancellationToken);
    }

    [Fact]
    public void Listens_on_the_loopback_address_only()
    {
        using var listener = new LoopbackListener(AnyPort);

        listener.Open();

        listener.Port.ShouldBeGreaterThan(0);
        listener.Socket.LocalEndPoint.ShouldBe(new IPEndPoint(IPAddress.Loopback, listener.Port));
        listener.Origin.ShouldBe(new Uri($"http://127.0.0.1:{listener.Port}/"));
    }

    [Fact]
    public void Refuses_a_port_that_is_taken()
    {
        using var first = new LoopbackListener(AnyPort);
        first.Open();
        using var second = new LoopbackListener(AnyPort with { Port = first.Port });

        Should.Throw<SocketException>(second.Open).SocketErrorCode.ShouldBe(SocketError.AddressAlreadyInUse);
    }

    [Fact]
    public void Has_no_port_before_it_is_open()
    {
        using var listener = new LoopbackListener(AnyPort);

        Should.Throw<InvalidOperationException>(() => listener.Port);
    }
}
