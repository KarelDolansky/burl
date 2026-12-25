using System.Net.Sockets;
using Burl.Host.Features.App;

namespace Burl.Host.Instance;

/// <summary>The running instance did not take the launch.</summary>
internal sealed class InstanceUnavailableException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>Hands a launch to the running instance.</summary>
internal sealed class LaunchForwarder(SingleInstance instance, InstanceEndpoint endpoint)
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// Sends the launch to the running instance. One that is starting does not listen yet, and one that ends lets this
    /// process take its place, so both are tried again until <paramref name="timeout"/>.
    /// </summary>
    /// <returns>Whether the running instance took the launch; <see langword="false"/> when no other process is it (any more).</returns>
    /// <exception cref="InstanceUnavailableException">No answer in time, or the instance refused the launch.</exception>
    public async Task<bool> TryForwardAsync(LaunchRequest launch, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(launch);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        var request = new ForwardRequest(InstanceProtocol.VersionOf(launch), launch, Guid.NewGuid());
        try
        {
            while (instance.Claim() == InstanceRole.Secondary)
            {
                if (await SendAsync(request, deadline.Token) is { } response)
                {
                    return response.Accepted
                        ? true
                        : throw new InstanceUnavailableException($"The running instance refused the launch: {response.Error}");
                }

                await Task.Delay(RetryDelay, deadline.Token);
            }

            return false;
        }
        catch (OperationCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InstanceUnavailableException($"Burl is already running but did not answer within {timeout.TotalSeconds:0} s.", e);
        }
        catch (Exception e) when (e is InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            throw new InstanceUnavailableException($"Burl is already running but the launch could not be forwarded: {e.Message}", e);
        }
    }

    /// <returns>The answer; <see langword="null"/> when nobody listens or the instance ended before it answered.</returns>
    private async Task<ForwardResponse?> SendAsync(ForwardRequest request, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = await endpoint.ConnectAsync(cancellationToken);
            await InstanceProtocol.WriteAsync(stream, request, cancellationToken);
            return await InstanceProtocol.ReadAsync<ForwardResponse>(stream, cancellationToken);
        }
        catch (Exception e) when (e is IOException or SocketException or TimeoutException)
        {
            return null;
        }
    }
}
