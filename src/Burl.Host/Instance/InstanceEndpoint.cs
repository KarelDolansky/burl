using System.IO.Pipes;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Burl.Host.Instance;

/// <summary>Where the running instance accepts forwarded launches.</summary>
internal abstract class InstanceEndpoint
{
    /// <summary>The longest socket path Linux accepts: <c>sun_path</c> without its terminating zero (unix(7)).</summary>
    internal const int MaxSocketPathBytes = 107;

    /// <summary>
    /// A named pipe that only the current user may open on Windows; a Unix domain socket in the private instance
    /// directory elsewhere, or in the user's runtime directory when the first path is too long for a socket.
    /// </summary>
    public static InstanceEndpoint For(string instanceDirectory) =>
        OperatingSystem.IsWindows()
            ? new NamedPipeInstanceEndpoint(PipeName(instanceDirectory))
            : new UnixSocketInstanceEndpoint(SocketPath(instanceDirectory, Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR")));

    /// <summary>The socket path or pipe name, for messages.</summary>
    public abstract string Address { get; }

    /// <exception cref="IOException">The endpoint cannot be created.</exception>
    /// <exception cref="SocketException">The socket cannot be bound.</exception>
    /// <exception cref="UnauthorizedAccessException">The pipe name exists already, or the socket path is not accessible.</exception>
    public abstract IInstanceListener Listen();

    /// <exception cref="SocketException">Nobody listens on the socket.</exception>
    /// <exception cref="TimeoutException">Nobody listens on the pipe.</exception>
    public abstract Task<Stream> ConnectAsync(CancellationToken cancellationToken);

    /// <summary>Pipe names are global on Windows: one per instance directory, which is per user and state directory.</summary>
    internal static string PipeName(string instanceDirectory) => NameOf(Path.GetFullPath(instanceDirectory).ToUpperInvariant());

    /// <param name="instanceDirectory">The private instance directory.</param>
    /// <param name="runtimeDirectory"><c>$XDG_RUNTIME_DIR</c>, which belongs to the user alone (XDG Base Directory Specification).</param>
    internal static string SocketPath(string instanceDirectory, string? runtimeDirectory)
    {
        var path = Path.Combine(instanceDirectory, "instance.sock");
        return Encoding.UTF8.GetByteCount(path) > MaxSocketPathBytes && Path.IsPathFullyQualified(runtimeDirectory ?? string.Empty)
            ? Path.Combine(runtimeDirectory!, NameOf(Path.GetFullPath(instanceDirectory)) + ".sock")
            : path;
    }

    private static string NameOf(string identity) =>
        "burl-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..32];
}

/// <summary>Accepts one connection after another until disposed.</summary>
internal interface IInstanceListener : IDisposable
{
    Task<Stream> AcceptAsync(CancellationToken cancellationToken);
}

internal sealed class UnixSocketInstanceEndpoint(string socketPath) : InstanceEndpoint
{
    public override string Address => socketPath;

    public override IInstanceListener Listen()
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            // Only the lock holder listens, so a socket file left by a crashed instance is safe to replace.
            File.Delete(socketPath);
            socket.Bind(new UnixDomainSocketEndPoint(socketPath));
            socket.Listen(backlog: 8);
            return new Listener(socket, socketPath);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public override async Task<Stream> ConnectAsync(CancellationToken cancellationToken)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private sealed class Listener(Socket socket, string socketPath) : IInstanceListener
    {
        public async Task<Stream> AcceptAsync(CancellationToken cancellationToken) =>
            new NetworkStream(await socket.AcceptAsync(cancellationToken), ownsSocket: true);

        public void Dispose()
        {
            socket.Dispose();
            File.Delete(socketPath);
        }
    }
}

internal sealed class NamedPipeInstanceEndpoint(string pipeName) : InstanceEndpoint
{
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;

    /// <summary>Holds a usual message, so a write completes without waiting for the reader.</summary>
    private const int BufferBytes = 64 * 1024;

    /// <summary>A pipe that is served by another client for a moment is free again within this time.</summary>
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(500);

    public override string Address => pipeName;

    /// <summary>The first pipe instance fails when the name exists already, so no other process can sit on it.</summary>
    public override IInstanceListener Listen() => new Listener(pipeName, Create(pipeName, Options | PipeOptions.FirstPipeInstance));

    public override async Task<Stream> ConnectAsync(CancellationToken cancellationToken)
    {
        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, Options);
        try
        {
            await pipe.ConnectAsync(ConnectTimeout, cancellationToken);
            return pipe;
        }
        catch
        {
            await pipe.DisposeAsync();
            throw;
        }
    }

    private static NamedPipeServerStream Create(string pipeName, PipeOptions options) =>
        new(
            pipeName,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            options,
            BufferBytes,
            BufferBytes);

    /// <summary>Keeps one waiting pipe instance, so a client finds the name while another one is served.</summary>
    private sealed class Listener(string pipeName, NamedPipeServerStream first) : IInstanceListener
    {
        private NamedPipeServerStream _waiting = first;

        public async Task<Stream> AcceptAsync(CancellationToken cancellationToken)
        {
            try
            {
                await _waiting.WaitForConnectionAsync(cancellationToken);
            }
            catch (IOException)
            {
                // A client that left while connecting makes this pipe instance unusable.
                var broken = _waiting;
                _waiting = Create(pipeName, Options);
                await broken.DisposeAsync();
                throw;
            }

            var connected = _waiting;
            _waiting = Create(pipeName, Options);
            return connected;
        }

        public void Dispose() => _waiting.Dispose();
    }
}
