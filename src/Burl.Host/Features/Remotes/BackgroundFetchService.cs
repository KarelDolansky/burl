using System.Collections.Concurrent;
using Burl.Core.Remotes;
using Burl.Core.Repositories;
using Burl.Core.Writing;
using Burl.Host.Features.Settings;
using Microsoft.Extensions.Options;

namespace Burl.Host.Features.Remotes;

/// <summary>
/// Fetches the open repositories every <see cref="BackgroundFetchOptions.Interval"/>, only while the user has turned it
/// on (<see cref="Preferences.FetchInBackground"/>). Repositories on servers and those that do not allow writes are left
/// alone. The repository watcher announces the refs that moved; a failure is only logged and waits for the next interval.
/// </summary>
internal sealed partial class BackgroundFetchService(
    RepositoryRegistry registry,
    RepositoryWriter writer,
    SettingsStore settings,
    IOptions<BackgroundFetchOptions> options,
    TimeProvider timeProvider,
    ILogger<BackgroundFetchService> logger) : BackgroundService
{
    private const int MaxParallelFetches = 4;

    /// <summary>When the last fetch of each repository started, by its common git directory: worktrees share remotes.</summary>
    private readonly ConcurrentDictionary<string, DateTimeOffset> _started = new(StringComparer.Ordinal);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Value.CheckInterval, timeProvider);
        try
        {
            do
            {
                await FetchDueAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Burl is closing.
        }
    }

    /// <summary>An exception that leaves a background service ends Burl, so every failure stays here.</summary>
    private async Task FetchDueAsync(CancellationToken stoppingToken)
    {
        try
        {
            if (!(await settings.GetAsync(stoppingToken)).Preferences.FetchInBackground)
            {
                return;
            }

            var open = registry.List()
                .Select(repository => repository.Context)
                .Where(repository => !repository.IsRemote)
                .DistinctBy(repository => repository.CommonDirectory)
                .ToList();
            foreach (var closed in _started.Keys.Except(open.Select(repository => repository.CommonDirectory)).ToList())
            {
                _started.TryRemove(closed, out _);
            }

            await Parallel.ForEachAsync(
                open.Where(IsDue),
                new ParallelOptions { MaxDegreeOfParallelism = MaxParallelFetches, CancellationToken = stoppingToken },
                async (repository, token) => await FetchAsync(repository, token));
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            LogFetchFailed(logger, ex);
        }
    }

    private bool IsDue(RepositoryContext repository) =>
        !_started.TryGetValue(repository.CommonDirectory, out var started) || timeProvider.GetUtcNow() - started >= options.Value.Interval;

    private async Task FetchAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        _started[repository.CommonDirectory] = timeProvider.GetUtcNow();
        try
        {
            await RemoteService.FetchInBackgroundAsync(writer, repository, options.Value.Timeout, cancellationToken);
        }
        catch (WritesNotAllowedException)
        {
            // The user has not trusted the repository; the view asks when they fetch it themselves.
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogFetchFailed(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Fetching in the background failed")]
    private static partial void LogFetchFailed(ILogger logger, Exception exception);
}
