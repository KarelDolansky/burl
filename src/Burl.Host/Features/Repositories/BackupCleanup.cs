using Burl.Core.GitSettings;
using Burl.Core.Repair;
using Burl.Core.Staging;

namespace Burl.Host.Features.Repositories;

/// <summary>Removes the copies of old discards, repairs, changes of settings and commit messages when Burl starts and once a day.</summary>
internal sealed partial class BackupCleanup(DiscardBackupStore discards, RepairStore repairs, SettingsBackupStore settings, CommitDraftStore drafts, TimeProvider timeProvider, ILogger<BackupCleanup> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, timeProvider);
        try
        {
            do
            {
                Prune("discards", discards.Prune);
                Prune("repairs", repairs.Prune);
                Prune("changes of settings", settings.Prune);
                Prune("commit messages", drafts.Prune);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Burl is closing.
        }
    }

    /// <summary>An exception that leaves a background service ends Burl.</summary>
    private void Prune(string kind, Action prune)
    {
        try
        {
            prune();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogPruneFailed(logger, kind, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Removing the copies of old {Kind} failed")]
    private static partial void LogPruneFailed(ILogger logger, string kind, Exception exception);
}
