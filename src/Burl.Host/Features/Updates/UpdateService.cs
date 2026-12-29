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
    private readonly SemaphoreSlim _checks = new(1, 1);
    private UpdateStatus? _status;
    private IAppRelease? _available;

    /// <summary>Cancelled when an update starts, replaced when it fails: no check runs during an update.</summary>
    private CancellationTokenSource _updateStarted = new();
    private volatile IAppRelease? _downloaded;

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
    /// background. Ends without an answer when an update starts or is under way.
    /// </summary>
    public async Task<UpdateStatus> CheckAsync(CancellationToken cancellationToken)
    {
        if (updater.IsInstalled)
        {
            await CheckAsync(isAsked: true, cancellationToken);
        }

        return Status;
    }

    /// <summary>One check at a time: one in the background is skipped when another runs.</summary>
    private async Task CheckAsync(bool isAsked, CancellationToken cancellationToken)
    {
        var updateStarted = UpdateStarted;
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, updateStarted);
        try
        {
            if (!await _checks.WaitAsync(isAsked ? Timeout.InfiniteTimeSpan : TimeSpan.Zero, ended.Token))
            {
                return;
            }

            try
            {
                // The linked token follows only a moment later.
                updateStarted.ThrowIfCancellationRequested();
                ChangeUnless(status => status with { Phase = UpdatePhase.Checking }, updateStarted);
                await FindReleaseAsync(isAsked, updateStarted, ended.Token);
            }
            finally
            {
                ChangeUnless(status => status with { Phase = UpdatePhase.Idle }, updateStarted);
                _checks.Release();
            }
        }
        catch (Exception) when (updateStarted.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            // The update installs the release that was found before.
        }
    }

    /// <summary>A failure is shown when the user asked, and only logged otherwise.</summary>
    private async Task FindReleaseAsync(bool isAsked, CancellationToken updateStarted, CancellationToken cancellationToken)
    {
        using var limit = new CancellationTokenSource(options.Value.CheckTimeout, timeProvider);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        try
        {
            var available = await updater.CheckAsync(either.Token);
            ChangeUnless(
                status =>
                {
                    _available = available;
                    return status with { AvailableVersion = available?.Version, Error = null };
                },
                updateStarted);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogCheckFailed(logger, ex);
            if (isAsked)
            {
                var reason = limit.IsCancellationRequested ? $"No answer within {options.Value.CheckTimeout.TotalSeconds:0} seconds." : ex.Message;
                ChangeUnless(status => status with { Error = $"Checking for updates failed: {reason}" }, updateStarted);
            }
        }
    }

    /// <summary>
    /// Downloads the available release in the background, then closes Burl; <see cref="ApplyDownloaded"/> does the rest.
    /// A check that is running ends. <see langword="false"/> when no update is available or one is under way.
    /// </summary>
    public bool StartRestartToUpdate()
    {
        IAppRelease release;
        lock (_lock)
        {
            if (_available is null || _updateStarted.IsCancellationRequested)
            {
                return false;
            }

            release = _available;
            _ = _updateStarted.CancelAsync();
            _status = CurrentStatus() with { Phase = UpdatePhase.Downloading, DownloadProgress = 0, Error = null };
        }

        notifications.Publish(AppNotifications.UpdateChanged);
        _ = Task.Run(() => RestartToUpdateAsync(release), CancellationToken.None);
        return true;
    }

    /// <summary>
    /// Starts the updater, which applies the release and starts Burl again, when Burl is closing for an update. The
    /// updater waits only a minute for Burl to exit, so this is the last step, after the running writes have ended.
    /// </summary>
    /// <returns>Why the update could not be applied; otherwise <see langword="null"/>.</returns>
    public string? ApplyDownloaded()
    {
        try
        {
            _downloaded?.ApplyAfterExit();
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
            if ((await settings.GetAsync(stoppingToken)).Preferences.CheckForUpdates)
            {
                await CheckAsync(isAsked: false, stoppingToken);
            }
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            LogCheckFailed(logger, ex);
        }
    }

    private async Task RestartToUpdateAsync(IAppRelease release)
    {
        try
        {
            await release.DownloadAsync(
                percent =>
                {
                    if (percent != Status.DownloadProgress)
                    {
                        Change(status => status with { DownloadProgress = percent });
                    }
                },
                lifetime.ApplicationStopping);
            Change(status => status with { Phase = UpdatePhase.Restarting, DownloadProgress = 100 });
            _downloaded = release;
            lifetime.StopApplication();
        }
        catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested)
        {
            // Burl is closing.
        }
        catch (Exception ex)
        {
            LogUpdateFailed(logger, ex);
            Change(status =>
            {
                _updateStarted = new CancellationTokenSource();
                return status with { Phase = UpdatePhase.Idle, DownloadProgress = null, Error = $"Updating failed: {ex.Message}" };
            });
        }
    }

    private CancellationToken UpdateStarted
    {
        get
        {
            lock (_lock)
            {
                return _updateStarted.Token;
            }
        }
    }

    private void ChangeUnless(Func<UpdateStatus, UpdateStatus> change, CancellationToken updateStarted) =>
        Change(status => updateStarted.IsCancellationRequested ? status : change(status));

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
