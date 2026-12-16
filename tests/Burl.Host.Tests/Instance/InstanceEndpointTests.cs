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

    private InstanceEndpoint Create(string transport) =>
        transport == "pipe"
            ? new NamedPipeInstanceEndpoint(InstanceEndpoint.PipeName(_directory.FullName))
            : new UnixSocketInstanceEndpoint(Path.Combine(_directory.FullName, "instance.sock"));
}
