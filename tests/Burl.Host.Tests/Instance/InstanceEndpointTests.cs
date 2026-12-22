using Burl.Host.Instance;

namespace Burl.Host.Tests.Instance;

/// <summary>Both transports run on every OS: .NET emulates named pipes with Unix domain sockets outside Windows.</summary>
public sealed class InstanceEndpointTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("burl-endpoint-");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Transports => ["socket", "pipe"];

    public void Dispose() => _directory.Delete(recursive: true);

    [Theory]
    [MemberData(nameof(Transports))]
    public async Task Listen_AcceptsOneConnectionAfterAnother(string transport)
    {
        var endpoint = Create(transport);
        using var listener = endpoint.Listen();

        for (var i = 0; i < 2; i++)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            deadline.CancelAfter(Timeout);
            var accepted = listener.AcceptAsync(deadline.Token);
            await using var client = await endpoint.ConnectAsync(deadline.Token);
            await using var server = await accepted;

            var received = new byte[1];
            var reading = server.ReadExactlyAsync(received, deadline.Token);
            await client.WriteAsync(new[] { (byte)i }, deadline.Token);
            await reading;

            received[0].ShouldBe((byte)i);
        }
    }

    [Theory]
    [MemberData(nameof(Transports))]
    public async Task ConnectAsync_WaitsUntilTheInstanceListens(string transport)
    {
        var endpoint = Create(transport);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(Timeout);

        var connecting = endpoint.ConnectAsync(deadline.Token);
        await Task.Delay(TimeSpan.FromMilliseconds(300), Ct);
        using var listener = endpoint.Listen();
        var accepted = listener.AcceptAsync(deadline.Token);

        await using var client = await connecting;
        await using var server = await accepted;
    }

    [Theory]
    [MemberData(nameof(Transports))]
    public async Task AcceptAsync_ServesTheNextClientAfterOneThatLeft(string transport)
    {
        var endpoint = Create(transport);
        using var listener = endpoint.Listen();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(Timeout);
        await (await endpoint.ConnectAsync(deadline.Token)).DisposeAsync();

        var received = ReceiveAsync(listener, deadline.Token);
        await using var client = await endpoint.ConnectAsync(deadline.Token);
        await client.WriteAsync(new byte[] { 7 }, deadline.Token);

        (await received).ShouldBe((byte)7);
    }

    [Fact]
    public void Listen_ThePipeNameCannotBeTakenTwice()
    {
        var endpoint = Create("pipe");
        using var listener = endpoint.Listen();

        Should.Throw<UnauthorizedAccessException>(() => endpoint.Listen().Dispose());
    }

    [Fact]
    public void PipeName_IsStablePerInstanceDirectory()
    {
        var name = InstanceEndpoint.PipeName(_directory.FullName);

        InstanceEndpoint.PipeName(_directory.FullName + Path.DirectorySeparatorChar + ".").ShouldBe(name);
        InstanceEndpoint.PipeName(Path.Combine(_directory.FullName, "other")).ShouldNotBe(name);
        name.ShouldMatch("^burl-[0-9a-f]{32}$");
    }

    [Theory]
    [InlineData(107, false)]
    [InlineData(108, true)]
    public void SocketPath_MovesToTheRuntimeDirectoryWhenItIsTooLong(int length, bool moves)
    {
        var directory = "/" + new string('d', length - "//instance.sock".Length);
        var usual = Path.Combine(directory, "instance.sock");
        usual.Length.ShouldBe(length);

        var path = InstanceEndpoint.SocketPath(directory, _directory.FullName);

        if (moves)
        {
            Path.GetDirectoryName(path).ShouldBe(_directory.FullName);
            Path.GetFileName(path).ShouldMatch(@"^burl-[0-9a-f]{32}\.sock$");
            InstanceEndpoint.SocketPath(directory + "x", _directory.FullName).ShouldNotBe(path);
        }
        else
        {
            path.ShouldBe(usual);
        }

        InstanceEndpoint.SocketPath(directory, null).ShouldBe(usual);
    }

    /// <summary>The first byte a client sends, past clients that left without one.</summary>
    private static async Task<byte> ReceiveAsync(IInstanceListener listener, CancellationToken cancellationToken)
    {
        var received = new byte[1];
        while (true)
        {
            try
            {
                await using var server = await listener.AcceptAsync(cancellationToken);
                if (await server.ReadAsync(received, cancellationToken) == 1)
                {
                    return received[0];
                }
            }
            catch (IOException)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
    }

    private InstanceEndpoint Create(string transport) =>
        transport == "pipe"
            ? new NamedPipeInstanceEndpoint(InstanceEndpoint.PipeName(_directory.FullName))
            : new UnixSocketInstanceEndpoint(Path.Combine(_directory.FullName, "instance.sock"));
}
