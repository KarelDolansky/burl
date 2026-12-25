using System.Threading.Channels;
using Burl.Core.Repositories;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Burl.Core.Watching;

/// <summary>A subscriber's notifications; disposing it unsubscribes.</summary>
public sealed class RepositorySubscription(
    ChannelReader<RepositoryEvent> events,
    Task<long> watching,
    Func<bool> reportsEveryChange,
    Func<ValueTask> unsubscribe) : IAsyncDisposable
{
    private int _disposed;

    public ChannelReader<RepositoryEvent> Events { get; } = events;

    /// <summary>
    /// Ends when every later change is reported; on a server that takes the first poll. The result is the moment
    /// (<see cref="TimeProvider.GetTimestamp"/>) before which this subscriber may have missed changes.
    /// </summary>
    public Task<long> Watching { get; } = watching;

    /// <summary><see cref="IRepositoryWatcher.ReportsEveryChange"/> of the repository's current watcher.</summary>
    public bool ReportsEveryChange => reportsEveryChange();

    public ValueTask DisposeAsync() =>
        Interlocked.Exchange(ref _disposed, 1) == 0 ? unsubscribe() : ValueTask.CompletedTask;
}

/// <summary>
/// One watcher per open repository with subscribers: started by the first subscription and stopped with the last one or
/// when the repository closes. A local repository is watched through the file system (<see cref="RepositoryWatcher"/>),
/// a repository on a server by polling (<see cref="PollingRepositoryWatcher"/>). A repository opened again gets a new
/// watcher, because its directories may be new ones. A watch failure is kept and sent to later subscribers.
/// </summary>
public sealed class RepositoryWatchers : IAsyncDisposable
{
    private readonly RepositoryRegistry _registry;
    private readonly IDirectoryWatching _directories;
    private readonly WatcherOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILoggerFactory _loggers;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _disposing = new();
    private Task _warmUps = Task.CompletedTask;

    public RepositoryWatchers(RepositoryRegistry registry, IDirectoryWatching directories, IOptions<WatcherOptions> options, TimeProvider timeProvider, ILoggerFactory loggers)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(directories);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(loggers);
        _registry = registry;
        _directories = directories;
        _options = options.Value;
        _timeProvider = timeProvider;
        _loggers = loggers;
        registry.Reopened += OnReopened;
    }

    /// <exception cref="RepositoryNotFoundException">No repository is open under <paramref name="repoId"/>.</exception>
    public RepositorySubscription Subscribe(string repoId)
    {
        var repository = _registry.Get(repoId);
        var channel = Channel.CreateUnbounded<RepositoryEvent>(new UnboundedChannelOptions { SingleReader = true });
        Entry? entry;
        IRepositoryWatcher watcher;
        IRepositoryWatcher? started = null;
        long changedAt;
        lock (_lock)
        {
            if (!_entries.TryGetValue(repoId, out entry))
            {
                entry = new Entry { ChangedAt = _timeProvider.GetTimestamp() };
                entry.Watcher = started = CreateWatcher(entry, repoId, repository);
                _entries[repoId] = entry;
            }

            watcher = entry.Watcher;
            changedAt = entry.ChangedAt;
            entry.Subscribers.Add(channel);
            if (entry.Failure is { } failure)
            {
                channel.Writer.TryWrite(new RepositoryEvent(RepositoryChanges.None, changedAt, failure));
            }
        }

        started?.Start();
        return new RepositorySubscription(
            channel.Reader,
            LatestAsync(watcher.Watching, changedAt),
            () => ReportsEveryChange(entry),
            () => UnsubscribeAsync(repoId, channel));
    }

    /// <summary>
    /// Starts watching a repository whose views are about to appear, so what they read first is not read again once they
    /// have subscribed. Without a subscription it ends after <see cref="WatcherOptions.WarmUp"/>. Never throws.
    /// </summary>
    public void WarmUp(string repoId)
    {
        lock (_lock)
        {
            _warmUps = Task.WhenAll(_warmUps.IsCompleted ? Task.CompletedTask : _warmUps, Task.Run(() => WarmUpAsync(repoId)));
        }
    }

    /// <summary>Ends every subscription of a repository and stops its watcher (the repository was closed).</summary>
    public async Task StopAsync(string repoId)
    {
        Entry? entry;
        lock (_lock)
        {
            if (!_entries.Remove(repoId, out entry))
            {
                return;
            }

            foreach (var subscriber in entry.Subscribers)
            {
                subscriber.Writer.TryComplete();
            }

            entry.Subscribers.Clear();
        }

        await EndAsync(entry);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposing.IsCancellationRequested)
        {
            return;
        }

        _registry.Reopened -= OnReopened;
        await _disposing.CancelAsync();
        Task warmUps;
        lock (_lock)
        {
            warmUps = _warmUps;
        }

        await warmUps;
        string[] ids;
        lock (_lock)
        {
            ids = [.. _entries.Keys];
        }

        foreach (var id in ids)
        {
            await StopAsync(id);
        }

        _disposing.Dispose();
    }

    private static async Task<long> LatestAsync(Task<long> watching, long changedAt) => Math.Max(await watching, changedAt);

    private async Task WarmUpAsync(string repoId)
    {
        try
        {
            await using var subscription = Subscribe(repoId);
            await Task.Delay(_options.WarmUp, _timeProvider, _disposing.Token);
        }
        catch (RepositoryNotFoundException)
        {
            // It was closed meanwhile.
        }
        catch (OperationCanceledException) when (_disposing.IsCancellationRequested)
        {
        }
    }

    private bool ReportsEveryChange(Entry entry)
    {
        lock (_lock)
        {
            return entry.Watcher.ReportsEveryChange;
        }
    }

    private void OnReopened(object? sender, RepositoryReopenedEventArgs e)
    {
        var repository = e.Repository;
        lock (_lock)
        {
            if (_entries.TryGetValue(repository.Id, out var entry))
            {
                var previous = entry.Watcher;
                entry.Watcher = CreateWatcher(entry, repository.Id, repository.Context);
                entry.Failure = null;
                entry.Replacement = ReplaceAsync(entry.Replacement, entry, previous, entry.Watcher);
            }
        }
    }

    /// <summary>
    /// Starts the new watcher in the background and reports what may have changed before. The previous one ends at once,
    /// also when its own start still waits for a drive or a server: its events do not count any more.
    /// </summary>
    private async Task ReplaceAsync(Task before, Entry entry, IRepositoryWatcher previous, IRepositoryWatcher next)
    {
        await Task.Yield();
        var ended = previous.DisposeAsync();
        await before;
        next.Start();
        var watching = await next.Watching;
        WatchFailure? failure;
        lock (_lock)
        {
            failure = entry.Failure;
        }

        Publish(entry, next, new RepositoryEvent(RepositoryChanges.Reopened | RepositoryChanges.All, watching, failure));
        await ended;
    }

    private IRepositoryWatcher CreateWatcher(Entry entry, string repoId, RepositoryContext repository)
    {
        IRepositoryWatcher watcher = null!;
        watcher = repository.IsRemote
            ? new PollingRepositoryWatcher(
                token => _registry.GetCurrentAsync(repoId, token),
                token => _registry.ReopenAsync(repoId, token),
                e => Publish(entry, watcher, e),
                _options,
                _timeProvider,
                _loggers.CreateLogger<PollingRepositoryWatcher>())
            : new RepositoryWatcher(
                repository,
                token => _registry.GetCurrentAsync(repoId, token),
                token => _registry.ReopenAsync(repoId, token),
                e => Publish(entry, watcher, e),
                _directories,
                _options,
                _timeProvider,
                _loggers.CreateLogger<RepositoryWatcher>());
        return watcher;
    }

    /// <summary>Drops the events of a watcher that was replaced meanwhile.</summary>
    private void Publish(Entry entry, IRepositoryWatcher source, RepositoryEvent repositoryEvent)
    {
        lock (_lock)
        {
            if (entry.Watcher != source)
            {
                return;
            }

            entry.ChangedAt = Math.Max(entry.ChangedAt, repositoryEvent.ChangedAt);
            if (repositoryEvent.Failure is { } failure)
            {
                entry.Failure = failure;
            }

            foreach (var subscriber in entry.Subscribers)
            {
                subscriber.Writer.TryWrite(repositoryEvent);
            }
        }
    }

    private async ValueTask UnsubscribeAsync(string repoId, Channel<RepositoryEvent> channel)
    {
        Entry? stopped = null;
        lock (_lock)
        {
            channel.Writer.TryComplete();
            if (_entries.TryGetValue(repoId, out var entry) && entry.Subscribers.Remove(channel) && entry.Subscribers.Count == 0)
            {
                _entries.Remove(repoId);
                stopped = entry;
            }
        }

        if (stopped is not null)
        {
            await EndAsync(stopped);
        }
    }

    private static async Task EndAsync(Entry entry)
    {
        await entry.Watcher.DisposeAsync();
        await entry.Replacement;
    }

    private sealed class Entry
    {
        public IRepositoryWatcher Watcher { get; set; } = null!;

        public Task Replacement { get; set; } = Task.CompletedTask;

        public List<Channel<RepositoryEvent>> Subscribers { get; } = [];

        public WatchFailure? Failure { get; set; }

        /// <summary>Changes before this moment were published, so a later subscriber has missed them.</summary>
        public long ChangedAt { get; set; }
    }
}
