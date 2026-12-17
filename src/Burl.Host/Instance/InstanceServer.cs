using System.Net.Sockets;
using Burl.Host.Features.App;
using Burl.Host.Shell;

namespace Burl.Host.Instance;

/// <summary>
/// In the primary instance, accepts launches forwarded by later processes over the <see cref="InstanceEndpoint"/>,
/// queues them for the UI and reveals the window.
/// </summary>
internal sealed partial class InstanceServer(
    SingleInstance instance,
    InstanceEndpoint endpoint,
    LaunchRequests requests,
    IAppShell shell,
    ILogger<InstanceServer> logger) : BackgroundService
{
    private static readonly TimeSpan ClientTimeout = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (instance.Role != InstanceRole.Primary)
        {
            return;
        }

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
                    var client = await listener.AcceptAsync(stoppingToken);
                    _ = ServeAsync(client, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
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
