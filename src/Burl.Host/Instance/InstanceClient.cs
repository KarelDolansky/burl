using System.Net.Sockets;
using Burl.Host.Features.App;

namespace Burl.Host.Instance;

/// <summary>The running instance did not take the launch.</summary>
internal sealed class InstanceUnavailableException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>Forwards a launch to the running instance.</summary>
internal static class InstanceClient
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// Connects and sends the launch. Retries until <paramref name="timeout"/>: the running instance may still be
    /// starting and not listen yet.
    /// </summary>
    /// <exception cref="InstanceUnavailableException">No answer in time, or the instance refused the launch.</exception>
    public static async Task ForwardAsync(string socketPath, LaunchRequest launch, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try
        {
            using var socket = await ConnectAsync(socketPath, deadline.Token);
            await using var stream = new NetworkStream(socket, ownsSocket: false);
            await InstanceProtocol.WriteAsync(stream, new ForwardRequest(InstanceProtocol.Version, launch), deadline.Token);
            var response = await InstanceProtocol.ReadAsync<ForwardResponse>(stream, deadline.Token);
            if (!response.Accepted)
            {
                throw new InstanceUnavailableException($"The running instance refused the launch: {response.Error}");
            }
        }
        catch (OperationCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InstanceUnavailableException($"Burl is already running but did not answer within {timeout.TotalSeconds:0} s.", e);
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            throw new InstanceUnavailableException($"Burl is already running but the launch could not be forwarded: {e.Message}", e);
        }
    }

    private static async Task<Socket> ConnectAsync(string socketPath, CancellationToken cancellationToken)
    {
        while (true)
        {
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellationToken);
                return socket;
            }
            catch (SocketException)
            {
                socket.Dispose();
                await Task.Delay(RetryDelay, cancellationToken);
            }
        }
    }
}
