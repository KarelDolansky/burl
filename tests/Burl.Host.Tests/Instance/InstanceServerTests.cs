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
    private readonly LaunchRequests _requests = new(new AppNotifications());

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<Exception> LostClients => [new IOException("The pipe is being closed."), new SocketException((int)SocketError.ConnectionAborted)];

    public void Dispose() => _state.Delete(recursive: true);

    [Theory]
    [MemberData(nameof(LostClients))]
    public async Task A_lost_client_does_not_end_the_forwarding(Exception failure)
    {
        using var instance = Launch();
        instance.Claim().ShouldBe(InstanceRole.Primary);
        using var later = Launch();
        var endpoint = new LosingEndpoint(new UnixSocketInstanceEndpoint(Path.Combine(_state.FullName, "test.sock")), failure);
        using var server = Server(instance, endpoint);
        await server.StartAsync(Ct);

        (await ForwardAsync(later, endpoint)).ShouldBeTrue();

        _requests.TakeAll().ShouldHaveSingleItem().Path.ShouldBe(_state.FullName);
        await server.StopAsync(Ct);
    }

    [Theory]
    [InlineData("socket")]
    [InlineData("pipe")]
    public async Task A_launch_waits_for_an_instance_that_is_starting(string transport)
    {
        using var instance = Launch();
        instance.Claim().ShouldBe(InstanceRole.Primary);
        using var later = Launch();
        InstanceEndpoint endpoint = transport == "pipe"
            ? new NamedPipeInstanceEndpoint(InstanceEndpoint.PipeName(_state.FullName))
            : new UnixSocketInstanceEndpoint(Path.Combine(_state.FullName, "test.sock"));
        using var server = Server(instance, endpoint);

        var forwarding = ForwardAsync(later, endpoint);
        await Task.Delay(TimeSpan.FromMilliseconds(300), Ct);
        await server.StartAsync(Ct);

        (await forwarding).ShouldBeTrue();
        _requests.TakeAll().ShouldHaveSingleItem().Path.ShouldBe(_state.FullName);
        await server.StopAsync(Ct);
    }

    private SingleInstance Launch()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [AppPaths.StateDirectoryKey] = _state.FullName })
            .Build();
        return new SingleInstance(AppPaths.FromConfiguration(configuration), new LaunchOptions(Browser: true, Port: null, SmokeTest: false));
    }

    private InstanceServer Server(SingleInstance instance, InstanceEndpoint endpoint) =>
        new(instance, endpoint, _requests, new HiddenShell(), Substitute.For<IHostApplicationLifetime>(), NullLogger<InstanceServer>.Instance);

    private Task<bool> ForwardAsync(SingleInstance later, InstanceEndpoint endpoint) =>
        new LaunchForwarder(later, endpoint).TryForwardAsync(new LaunchRequest(_state.FullName, IsExplicit: true), TimeSpan.FromSeconds(10), Ct);

    private sealed class HiddenShell : IAppShell
    {
        public void Run(Uri startUrl)
        {
        }

        public void Reveal()
        {
        }

        public bool IsOnWayland => false;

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
