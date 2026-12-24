using Burl.Core.Staging;

namespace Burl.Host.Features.Repositories;

/// <summary>Removes the copies of old discards when Burl starts and once a day.</summary>
internal sealed partial class DiscardBackupCleanup(DiscardBackupStore backups, TimeProvider timeProvider, ILogger<DiscardBackupCleanup> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, timeProvider);
        try
        {
            do
            {
                Prune();
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Burl is closing.
        }
    }

    /// <summary>An exception that leaves a background service ends Burl.</summary>
    private void Prune()
    {
        try
        {
            backups.Prune();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogPruneFailed(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Removing the copies of old discards failed")]
    private static partial void LogPruneFailed(ILogger logger, Exception exception);
}
