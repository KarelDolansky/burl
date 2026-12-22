using System.Net.Sockets;
using Burl.Host.Cli;
using Burl.Host.Features.App;
using Burl.Host.Hosting;
using Burl.Host.Instance;
using Burl.Host.Shell;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Burl.Host.Tests.Instance;

public sealed class InstanceServerTests : IDisposable
{
    private readonly DirectoryInfo _state = Directory.CreateTempSubdirectory("burl-server-");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<Exception> LostClients => [new IOException("The pipe is being closed."), new SocketException((int)SocketError.ConnectionAborted)];

    public void Dispose() => _state.Delete(recursive: true);

    [Theory]
    [MemberData(nameof(LostClients))]
    public async Task A_lost_client_does_not_end_the_forwarding(Exception failure)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [AppPaths.StateDirectoryKey] = _state.FullName })
            .Build();
        using var instance = new SingleInstance(
            AppPaths.FromConfiguration(configuration), new LaunchOptions(Browser: true, Port: null, SmokeTest: false), NullLogger<SingleInstance>.Instance);
        instance.Claim().ShouldBe(InstanceRole.Primary);
        var requests = new LaunchRequests(new AppNotifications());
        var endpoint = new LosingEndpoint(new UnixSocketInstanceEndpoint(Path.Combine(_state.FullName, "test.sock")), failure);
        using var server = new InstanceServer(
            instance, endpoint, requests, new HiddenShell(), Substitute.For<IHostApplicationLifetime>(), NullLogger<InstanceServer>.Instance);
        await server.StartAsync(Ct);

        await InstanceClient.ForwardAsync(endpoint, new LaunchRequest(_state.FullName, IsExplicit: true), TimeSpan.FromSeconds(10), Ct);

        requests.TakeAll().ShouldHaveSingleItem().Path.ShouldBe(_state.FullName);
        await server.StopAsync(Ct);
    }

    private sealed class HiddenShell : IAppShell
    {
        public void Run(Uri startUrl)
        {
        }

        public void Reveal()
        {
        }

        public bool Close() => false;
    }

    /// <summary>Fails to accept the first client.</summary>
    private sealed class LosingEndpoint(InstanceEndpoint endpoint, Exception failure) : InstanceEndpoint
    {
        public override string Address => endpoint.Address;

        public override IInstanceListener Listen() => new Listener(endpoint.Listen(), failure);

        public override Task<Stream> ConnectAsync(CancellationToken cancellationToken) => endpoint.ConnectAsync(cancellationToken);

        private sealed class Listener(IInstanceListener listener, Exception failure) : IInstanceListener
        {
            private bool _failed;

            public Task<Stream> AcceptAsync(CancellationToken cancellationToken)
            {
                if (_failed)
                {
                    return listener.AcceptAsync(cancellationToken);
                }

                _failed = true;
                return Task.FromException<Stream>(failure);
            }

            public void Dispose() => listener.Dispose();
        }
    }
}
