using Burl.Host.Features.App;
using Burl.Host.Features.Settings;
using Microsoft.Extensions.Options;

namespace Burl.Host.Features.Updates;

/// <summary>What the update banner shows.</summary>
public enum UpdatePhase
{
    Idle,
    Checking,
    Downloading,

    /// <summary>The update is downloaded and Burl is closing so that the updater can apply it.</summary>
    Restarting,
}

/// <param name="Supported">An installed build; development builds never update.</param>
/// <param name="CurrentVersion">The running version, when installed.</param>
/// <param name="AvailableVersion">A newer release found by the last check.</param>
/// <param name="Phase">What the updater is doing.</param>
/// <param name="DownloadProgress">Percent downloaded while downloading.</param>
/// <param name="Error">Why the last download, or the last check the user asked for, failed.</param>
public sealed record UpdateStatus(
    bool Supported,
    string? CurrentVersion,
    string? AvailableVersion,
    UpdatePhase Phase,
    int? DownloadProgress,
    string? Error);

/// <summary>
/// Looks for a newer release at startup and every <see cref="UpdateOptions.CheckInterval"/> unless the user turned it
/// off, and updates only when the user asks. Every change is announced as <c>update-changed</c>.
/// <see cref="HttpClient"/> reports a timeout as a cancellation, so only a cancelled token means that Burl is closing.
/// </summary>
internal sealed partial class UpdateService(
    IAppUpdater updater,
    SettingsStore settings,
    AppNotifications notifications,
    IHostApplicationLifetime lifetime,
    IOptions<UpdateOptions> options,
    TimeProvider timeProvider,
    ILogger<UpdateService> logger) : BackgroundService
{
    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _work = new(1, 1);
    private UpdateStatus? _status;
    private volatile bool _applyAtExit;

    public UpdateStatus Status
    {
        get
        {
            lock (_lock)
            {
                return CurrentStatus();
            }
        }
    }

    /// <summary>
    /// Checks because the user asks, so the answer is always that of a check: it waits for one that runs in the
    /// background. Does nothing while an update is under way.
    /// </summary>
    public async Task<UpdateStatus> CheckAsync(CancellationToken cancellationToken)
    {
        if (!updater.IsInstalled || IsUpdating(Status))
        {
            return Status;
        }

        await _work.WaitAsync(cancellationToken);
        await CheckAndReleaseAsync(isAsked: true, cancellationToken);
        return Status;
    }

    /// <summary>Checks with the work taken, and gives it back. A failure of a check in the background is only logged.</summary>
    private async Task CheckAndReleaseAsync(bool isAsked, CancellationToken cancellationToken)
    {
        Change(status => IsUpdating(status) ? status : status with { Phase = UpdatePhase.Checking });
        using var limit = new CancellationTokenSource(options.Value.CheckTimeout, timeProvider);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        try
        {
            var available = await updater.CheckAsync(either.Token);
            Change(status => status with { AvailableVersion = available, Error = null });
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogCheckFailed(logger, ex);
            if (isAsked)
            {
                var reason = limit.IsCancellationRequested ? $"No answer within {options.Value.CheckTimeout.TotalSeconds:0} seconds." : ex.Message;
                Change(status => status with { Error = $"Checking for updates failed: {reason}" });
            }
        }
        finally
        {
            Change(status => IsUpdating(status) ? status : status with { Phase = UpdatePhase.Idle });
            _work.Release();
        }
    }

    /// <summary>
    /// Downloads the available release in the background, then closes Burl; <see cref="ApplyDownloaded"/> does the rest.
    /// A check that is running ends first. <see langword="false"/> when no update is available or one is under way.
    /// </summary>
    public bool StartRestartToUpdate()
    {
        lock (_lock)
        {
            if (CurrentStatus().AvailableVersion is null || IsUpdating(CurrentStatus()))
            {
                return false;
            }

            _status = CurrentStatus() with { Phase = UpdatePhase.Downloading, DownloadProgress = 0, Error = null };
        }

        notifications.Publish(AppNotifications.UpdateChanged);
        _ = Task.Run(RestartToUpdateAsync, CancellationToken.None);
        return true;
    }

    /// <summary>
    /// Starts the updater, which applies the release and starts Burl again, when Burl is closing for an update. The
    /// updater waits only a minute for Burl to exit, so this is the last step, after the running writes have ended.
    /// </summary>
    /// <returns>Why the update could not be applied; otherwise <see langword="null"/>.</returns>
    public string? ApplyDownloaded()
    {
        if (!_applyAtExit)
        {
            return null;
        }

        try
        {
            updater.ApplyAfterExit();
            return null;
        }
        catch (Exception ex)
        {
            LogUpdateFailed(logger, ex);
            return ex.Message;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!updater.IsInstalled)
        {
            return;
        }

        using var timer = new PeriodicTimer(options.Value.CheckInterval, timeProvider);
        try
        {
            do
            {
                await CheckIfWantedAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Burl is closing.
        }
    }

    /// <summary>A failure waits for the next interval: an exception that leaves a background service ends Burl.</summary>
    private async Task CheckIfWantedAsync(CancellationToken stoppingToken)
    {
        try
        {
            if ((await settings.GetAsync(stoppingToken)).Preferences.CheckForUpdates && await _work.WaitAsync(TimeSpan.Zero, stoppingToken))
            {
                await CheckAndReleaseAsync(isAsked: false, stoppingToken);
            }
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            LogCheckFailed(logger, ex);
        }
    }

    private async Task RestartToUpdateAsync()
    {
        try
        {
            await _work.WaitAsync(lifetime.ApplicationStopping);
            await updater.DownloadAsync(
                percent =>
                {
                    if (percent != Status.DownloadProgress)
                    {
                        Change(status => status with { DownloadProgress = percent });
                    }
                },
                lifetime.ApplicationStopping);
            Change(status => status with { Phase = UpdatePhase.Restarting, DownloadProgress = 100 });
            _applyAtExit = true;
            lifetime.StopApplication();
        }
        catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested)
        {
            // Burl is closing.
        }
        catch (Exception ex)
        {
            LogUpdateFailed(logger, ex);
            Change(status => status with { Phase = UpdatePhase.Idle, DownloadProgress = null, Error = $"Updating failed: {ex.Message}" });
            _work.Release();
        }
    }

    private static bool IsUpdating(UpdateStatus status) => status.Phase is UpdatePhase.Downloading or UpdatePhase.Restarting;

    private void Change(Func<UpdateStatus, UpdateStatus> change)
    {
        lock (_lock)
        {
            _status = change(CurrentStatus());
        }

        notifications.Publish(AppNotifications.UpdateChanged);
    }

    private UpdateStatus CurrentStatus() =>
        _status ??= new UpdateStatus(updater.IsInstalled, updater.IsInstalled ? updater.CurrentVersion : null, null, UpdatePhase.Idle, null, null);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Checking for updates failed")]
    private static partial void LogCheckFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Downloading or applying the update failed")]
    private static partial void LogUpdateFailed(ILogger logger, Exception exception);
}
