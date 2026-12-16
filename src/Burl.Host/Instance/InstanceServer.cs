using System.Net.Sockets;
using Burl.Host.Features.App;
using Burl.Host.Hosting;
using Burl.Host.Shell;

namespace Burl.Host.Instance;

/// <summary>
/// In the primary instance, accepts launches forwarded by later processes over a Unix domain socket in the private
/// instance directory (supported on Linux and Windows 10+), queues them for the UI and reveals the window.
/// </summary>
internal sealed partial class InstanceServer(
    SingleInstance instance,
    AppPaths paths,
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

        var socketPath = paths.InstanceSocketFile;
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            // Holding the lock makes a socket file left by a crashed instance safe to replace.
            File.Delete(socketPath);
            listener.Bind(new UnixDomainSocketEndPoint(socketPath));
            listener.Listen(backlog: 8);
        }
        catch (Exception e) when (e is SocketException or IOException or ArgumentException or UnauthorizedAccessException)
        {
            LogListenFailed(logger, e, socketPath);
            return;
        }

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
        finally
        {
            File.Delete(socketPath);
        }
    }

    private async Task ServeAsync(Socket client, CancellationToken stoppingToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeout.CancelAfter(ClientTimeout);
        await using var stream = new NetworkStream(client, ownsSocket: true);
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
        if (request.Version != InstanceProtocol.Version)
        {
            return new ForwardResponse(false, $"The running instance speaks protocol {InstanceProtocol.Version}, not {request.Version}.");
        }

        if (request.Launch is not { Path: { } path } || !Path.IsPathFullyQualified(path))
        {
            return new ForwardResponse(false, "The forwarded path is not absolute.");
        }

        requests.Add(request.Launch);
        shell.Reveal();
        return new ForwardResponse(true, null);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Cannot listen on the instance socket {SocketPath}; later launches cannot be forwarded")]
    private static partial void LogListenFailed(ILogger logger, Exception exception, string socketPath);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A forwarded launch failed")]
    private static partial void LogForwardFailed(ILogger logger, Exception exception);
}
