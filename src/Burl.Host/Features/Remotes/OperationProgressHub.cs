using System.Collections.Concurrent;
using System.Threading.Channels;
using Burl.Core.Remotes;

namespace Burl.Host.Features.Remotes;

/// <summary>
/// Hands the progress of a running fetch, pull or push to the client that started it. The client picks an operation
/// id, subscribes to it and sends it with the request; either side may come first. Only the latest line is kept.
/// An operation that ended is remembered for a while, so a client that subscribes late does not wait for it.
/// </summary>
public sealed class OperationProgressHub(TimeProvider time)
{
    internal static readonly TimeSpan EndedLifetime = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<(string RepoId, string OperationId), Channel<RemoteProgress>> _channels = new();

    private readonly ConcurrentDictionary<(string RepoId, string OperationId), DateTimeOffset> _ended = new();

    /// <summary>The progress sink of an operation; disposing it ends the subscriber's stream.</summary>
    public Publisher Publish(string repoId, string operationId) => new(this, (repoId, operationId), Get((repoId, operationId)));

    /// <summary>The progress of an operation until it ends; disposing it forgets an operation that never started.</summary>
    public Subscription Subscribe(string repoId, string operationId)
    {
        var key = (repoId, operationId);
        var channel = Get(key);
        if (_ended.ContainsKey(key))
        {
            channel.Writer.TryComplete();
        }

        return new Subscription(this, key, channel);
    }

    private Channel<RemoteProgress> Get((string, string) key) =>
        _channels.GetOrAdd(key, static _ => Channel.CreateBounded<RemoteProgress>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        }));

    /// <summary>Remembered before the channel goes, so a subscriber finds the one or the other.</summary>
    private void End((string, string) key, Channel<RemoteProgress> channel)
    {
        var now = time.GetUtcNow();
        foreach (var ended in _ended.Where(ended => now - ended.Value > EndedLifetime))
        {
            _ended.TryRemove(ended);
        }

        _ended[key] = now;
        channel.Writer.TryComplete();
        Remove(key, channel);
    }

    private void Remove((string, string) key, Channel<RemoteProgress> channel) =>
        _channels.TryRemove(new KeyValuePair<(string, string), Channel<RemoteProgress>>(key, channel));

    public sealed class Publisher : IPullProgress, IDisposable
    {
        private readonly OperationProgressHub _hub;
        private readonly (string, string) _key;
        private readonly Channel<RemoteProgress> _channel;
        private volatile bool _isWriting;

        internal Publisher(OperationProgressHub hub, (string, string) key, Channel<RemoteProgress> channel)
        {
            _hub = hub;
            _key = key;
            _channel = channel;
        }

        public void Report(string value) => _channel.Writer.TryWrite(RemoteProgress.Parse(value) with { CanCancel = !_isWriting });

        public void StartWriting()
        {
            _isWriting = true;
            Report("Updating files");
        }

        public void Dispose() => _hub.End(_key, _channel);
    }

    public sealed class Subscription : IDisposable
    {
        private readonly OperationProgressHub _hub;
        private readonly (string, string) _key;
        private readonly Channel<RemoteProgress> _channel;

        internal Subscription(OperationProgressHub hub, (string, string) key, Channel<RemoteProgress> channel)
        {
            _hub = hub;
            _key = key;
            _channel = channel;
        }

        public ChannelReader<RemoteProgress> Progress => _channel.Reader;

        public void Dispose() => _hub.Remove(_key, _channel);
    }
}
