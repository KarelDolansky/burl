using System.Collections.Concurrent;
using System.Net.Sockets;
using Burl.Core.Ssh;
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

    private static readonly TimeSpan AcceptRetryDelay = TimeSpan.FromSeconds(1);

    private readonly ConcurrentDictionary<Guid, bool> _accepted = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (instance.Role != InstanceRole.Primary)
        {
            if (instance.Failure is { } failure)
            {
                LogNoAccess(logger, failure);
            }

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
                    if (await AcceptAsync(listener, stopping) is { } client)
                    {
                        _ = ServeAsync(client, stoppingToken);
                    }
                }
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
            }
        }
    }

    /// <returns>The next client, or <see langword="null"/> when this one was lost, for example because it gave up while connecting.</returns>
    private async Task<Stream?> AcceptAsync(IInstanceListener listener, CancellationToken stopping)
    {
        try
        {
            return await listener.AcceptAsync(stopping);
        }
        catch (Exception e) when (e is IOException or SocketException && !stopping.IsCancellationRequested)
        {
            LogAcceptFailed(logger, e);
            await Task.Delay(AcceptRetryDelay, stopping);
            return null;
        }
    }

    private async Task ServeAsync(Stream client, CancellationToken stoppingToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeout.CancelAfter(ClientTimeout);
        await using var stream = client;
        try
        {
            await InstanceProtocol.WriteAsync(stream, await ReceiveAsync(stream, timeout.Token), timeout.Token);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or SocketException)
        {
            LogForwardFailed(logger, e);
        }
    }

    private async Task<ForwardResponse> ReceiveAsync(Stream stream, CancellationToken cancellationToken)
    {
        try
        {
            return Accept(await InstanceProtocol.ReadAsync<ForwardRequest>(stream, cancellationToken));
        }
        catch (InvalidDataException e)
        {
            LogForwardFailed(logger, e);
            return new ForwardResponse(false, e.Message);
        }
    }

    private ForwardResponse Accept(ForwardRequest request)
    {
        if (request.Version is < InstanceProtocol.MinVersion or > InstanceProtocol.Version)
        {
            return new ForwardResponse(false, $"The running instance speaks protocol {InstanceProtocol.MinVersion} to {InstanceProtocol.Version}, not {request.Version}; restart Burl.");
        }

        if (request.Launch is not { Path: { } path } || !(Path.IsPathFullyQualified(path) || SshLocation.LooksRemote(path)))
        {
            return new ForwardResponse(false, "The forwarded path is not absolute.");
        }

        if (request.Id is { } id && !_accepted.TryAdd(id, true))
        {
            return new ForwardResponse(true, null);
        }

        requests.Add(request.Launch);
        shell.Reveal();
        return new ForwardResponse(true, null);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "No access to the instance lock; Burl works on its own and later launches are not forwarded to it")]
    private static partial void LogNoAccess(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Cannot listen on the instance endpoint {Address}; later launches cannot be forwarded")]
    private static partial void LogListenFailed(ILogger logger, Exception exception, string address);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A launch could not connect to be forwarded")]
    private static partial void LogAcceptFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A forwarded launch failed")]
    private static partial void LogForwardFailed(ILogger logger, Exception exception);
}
