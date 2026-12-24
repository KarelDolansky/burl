using System.Threading.Channels;
using Burl.Core.Repositories;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Burl.Core.Watching;

/// <summary>A subscriber's notifications; disposing it unsubscribes.</summary>
public sealed class RepositorySubscription(ChannelReader<RepositoryEvent> events, Task watching, Func<ValueTask> unsubscribe) : IAsyncDisposable
{
    private int _disposed;

    public ChannelReader<RepositoryEvent> Events { get; } = events;

    /// <summary>Ends when every later change is reported; on a server that takes the first poll.</summary>
    public Task Watching { get; } = watching;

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
    private readonly WatcherOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILoggerFactory _loggers;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    public RepositoryWatchers(RepositoryRegistry registry, IOptions<WatcherOptions> options, TimeProvider timeProvider, ILoggerFactory loggers)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(loggers);
        _registry = registry;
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
        IRepositoryWatcher watcher;
        IRepositoryWatcher? started = null;
        lock (_lock)
        {
            if (!_entries.TryGetValue(repoId, out var entry))
            {
                entry = new Entry();
                entry.Watcher = started = CreateWatcher(entry, repoId, repository);
                _entries[repoId] = entry;
            }

            watcher = entry.Watcher;
            entry.Subscribers.Add(channel);
            if (entry.Failure is { } failure)
            {
                channel.Writer.TryWrite(new RepositoryEvent(RepositoryChanges.None, failure));
            }
        }

        started?.Start();
        return new RepositorySubscription(channel.Reader, watcher.Watching, () => UnsubscribeAsync(repoId, channel));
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
        _registry.Reopened -= OnReopened;
        string[] ids;
        lock (_lock)
        {
            ids = [.. _entries.Keys];
        }

        foreach (var id in ids)
        {
            await StopAsync(id);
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

    /// <summary>Starts the new watcher in the background, reports what may have changed before, and ends the previous one.</summary>
    private async Task ReplaceAsync(Task before, Entry entry, IRepositoryWatcher previous, IRepositoryWatcher next)
    {
        await Task.Yield();
        await before;
        next.Start();
        await next.Watching;
        Publish(entry, next, new RepositoryEvent(RepositoryChanges.Reopened | RepositoryChanges.All));
        await previous.DisposeAsync();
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
    }
}
