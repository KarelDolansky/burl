using Burl.Host.Features.App;

namespace Burl.Host.Instance;

/// <summary>The running instance did not take the launch.</summary>
internal sealed class InstanceUnavailableException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>Forwards a launch to the running instance.</summary>
internal static class InstanceClient
{
    /// <summary>
    /// Connects and sends the launch. Waits up to <paramref name="timeout"/>: the running instance may still be
    /// starting and not listen yet.
    /// </summary>
    /// <exception cref="InstanceUnavailableException">No answer in time, or the instance refused the launch.</exception>
    public static async Task ForwardAsync(InstanceEndpoint endpoint, LaunchRequest launch, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try
        {
            await using var stream = await endpoint.ConnectAsync(deadline.Token);
            await InstanceProtocol.WriteAsync(stream, new ForwardRequest(InstanceProtocol.VersionOf(launch), launch), deadline.Token);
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
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            throw new InstanceUnavailableException($"Burl is already running but the launch could not be forwarded: {e.Message}", e);
        }
    }
}
