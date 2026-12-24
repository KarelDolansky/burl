using System.Net;
using System.Net.Sockets;
using Burl.Host.Cli;
using Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets;

namespace Burl.Host.Security;

/// <summary>
/// Listens on the port of the launch, or on a free one, before the server has started: the window opens the start page
/// meanwhile, and its connection waits until the server accepts it.
/// </summary>
internal sealed class LoopbackListener(LaunchOptions options) : ILocalEndpoint, IDisposable
{
    private Socket? _socket;

    /// <summary>The listening socket, for the server; it closes it when it stops.</summary>
    public Socket Socket => _socket ?? throw new InvalidOperationException("The port is not open yet.");

    public int Port => ((IPEndPoint)Socket.LocalEndPoint!).Port;

    public string Authority => $"127.0.0.1:{Port}";

    public Uri Origin => new($"http://{Authority}/");

    /// <exception cref="SocketException">The port is taken or not allowed.</exception>
    public void Open()
    {
        var socket = SocketTransportOptions.CreateDefaultBoundListenSocket(new IPEndPoint(IPAddress.Loopback, options.Port ?? 0));
        try
        {
            socket.Listen();
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        _socket = socket;
    }

    public void Dispose() => _socket?.Dispose();
}
