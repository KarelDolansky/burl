using System.Threading.Channels;
using Burl.Core.Repositories;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Burl.Core.Watching;

/// <summary>A subscriber's notifications; disposing it unsubscribes.</summary>
public sealed class RepositorySubscription(ChannelReader<RepositoryEvent> events, Func<ValueTask> unsubscribe) : IAsyncDisposable
{
    private int _disposed;

    public ChannelReader<RepositoryEvent> Events { get; } = events;

    public ValueTask DisposeAsync() =>
        Interlocked.Exchange(ref _disposed, 1) == 0 ? unsubscribe() : ValueTask.CompletedTask;
}

/// <summary>
/// One watcher per open repository with subscribers: started by the first subscription and stopped with the last one or
/// when the repository closes. A local repository is watched through the file system (<see cref="RepositoryWatcher"/>),
/// a repository on a server by polling (<see cref="PollingRepositoryWatcher"/>). A watch failure is kept and sent to
/// later subscribers.
/// </summary>
public sealed class RepositoryWatchers(
    RepositoryRegistry registry,
    IOptions<WatcherOptions> options,
    TimeProvider timeProvider,
    ILoggerFactory loggers) : IAsyncDisposable
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <exception cref="RepositoryNotFoundException">No repository is open under <paramref name="repoId"/>.</exception>
    public RepositorySubscription Subscribe(string repoId)
    {
        var repository = registry.Get(repoId);
        var channel = Channel.CreateUnbounded<RepositoryEvent>(new UnboundedChannelOptions { SingleReader = true });
        Entry? started = null;
        lock (_lock)
        {
            if (!_entries.TryGetValue(repoId, out var entry))
            {
                entry = new Entry();
                entry.Watcher = repository.IsRemote
                    ? new PollingRepositoryWatcher(() => registry.Get(repoId), e => Publish(entry, e), options.Value, timeProvider, loggers.CreateLogger<PollingRepositoryWatcher>())
                    : new RepositoryWatcher(() => registry.Get(repoId), e => Publish(entry, e), options.Value, timeProvider, loggers.CreateLogger<RepositoryWatcher>());
                _entries[repoId] = entry;
                started = entry;
            }

            entry.Subscribers.Add(channel);
            if (entry.Failure is { } failure)
            {
                channel.Writer.TryWrite(new RepositoryEvent(RepositoryChanges.None, failure));
            }
        }

        started?.Watcher.Start();
        return new RepositorySubscription(channel.Reader, () => UnsubscribeAsync(repoId, channel));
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

        await entry.Watcher.DisposeAsync();
    }

    public async ValueTask DisposeAsync()
    {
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

    private void Publish(Entry entry, RepositoryEvent repositoryEvent)
    {
        lock (_lock)
        {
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
            await stopped.Watcher.DisposeAsync();
        }
    }

    private sealed class Entry
    {
        public IRepositoryWatcher Watcher { get; set; } = null!;

        public List<Channel<RepositoryEvent>> Subscribers { get; } = [];

        public WatchFailure? Failure { get; set; }
    }
}
