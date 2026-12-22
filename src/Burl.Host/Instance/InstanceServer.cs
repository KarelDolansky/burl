using System.Net.Sockets;
using Burl.Host.Features.App;
using Burl.Host.Shell;

namespace Burl.Host.Instance;

/// <summary>
/// In the primary instance, accepts launches forwarded by later processes over the <see cref="InstanceEndpoint"/>,
/// queues them for the UI and reveals the window. When the application begins to stop, it gives up the instance: a stop
/// can wait for a running write, and a launch in the meantime starts its own instance.
/// </summary>
internal sealed partial class InstanceServer(
    SingleInstance instance,
    InstanceEndpoint endpoint,
    LaunchRequests requests,
    IAppShell shell,
    IHostApplicationLifetime lifetime,
    ILogger<InstanceServer> logger) : BackgroundService
{
    private static readonly TimeSpan ClientTimeout = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (instance.Role != InstanceRole.Primary)
        {
            return;
        }

        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, lifetime.ApplicationStopping);
        await ListenAsync(stopping.Token, stoppingToken);
        await Task.Delay(Timeout.Infinite, stopping.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        instance.Release();
    }

    /// <summary>Accepts launches until <paramref name="stopping"/>, or returns when the endpoint cannot be created.</summary>
    private async Task ListenAsync(CancellationToken stopping, CancellationToken stoppingToken)
    {
        IInstanceListener listener;
        try
        {
            listener = endpoint.Listen();
        }
        catch (Exception e) when (e is SocketException or IOException or ArgumentException or UnauthorizedAccessException)
        {
            LogListenFailed(logger, e, endpoint.Address);
            return;
        }

        using (listener)
        {
            try
            {
                while (true)
                {
                    var client = await listener.AcceptAsync(stopping);
                    _ = ServeAsync(client, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
            }
        }
    }

    private async Task ServeAsync(Stream client, CancellationToken stoppingToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeout.CancelAfter(ClientTimeout);
        await using var stream = client;
        try
        {
            var request = await InstanceProtocol.ReadAsync<ForwardRequest>(stream, timeout.Token);
            var response = Accept(request);
            await InstanceProtocol.WriteAsync(stream, response, timeout.Token);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or OperationCanceledException or SocketException)
        {
            LogForwardFailed(logger, e);
        }
    }

    private ForwardResponse Accept(ForwardRequest request)
    {
        if (request.Version is < InstanceProtocol.MinVersion or > InstanceProtocol.Version)
        {
            return new ForwardResponse(false, $"The running instance speaks protocol {InstanceProtocol.MinVersion} to {InstanceProtocol.Version}, not {request.Version}; restart Burl.");
        }

        if (request.Launch is not { Path: { } path } || !Path.IsPathFullyQualified(path))
        {
            return new ForwardResponse(false, "The forwarded path is not absolute.");
        }

        requests.Add(request.Launch);
        shell.Reveal();
        return new ForwardResponse(true, null);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Cannot listen on the instance endpoint {Address}; later launches cannot be forwarded")]
    private static partial void LogListenFailed(ILogger logger, Exception exception, string address);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A forwarded launch failed")]
    private static partial void LogForwardFailed(ILogger logger, Exception exception);
}
