using System.Collections.Concurrent;
using System.Threading.Channels;
using Burl.Core.Remotes;

namespace Burl.Host.Features.Remotes;

/// <summary>
/// Hands the progress of a running fetch, pull or push to the client that started it. The client picks an operation
/// id, subscribes to it and sends it with the request; either side may come first. Only the latest line is kept.
/// </summary>
public sealed class OperationProgressHub
{
    private readonly ConcurrentDictionary<(string RepoId, string OperationId), Channel<RemoteProgress>> _channels = new();

    /// <summary>The progress sink of an operation; disposing it ends the subscriber's stream.</summary>
    public Publisher Publish(string repoId, string operationId) => new(this, (repoId, operationId), Get((repoId, operationId)));

    /// <summary>The progress of an operation until it ends; disposing it forgets an operation that never started.</summary>
    public Subscription Subscribe(string repoId, string operationId) => new(this, (repoId, operationId), Get((repoId, operationId)));

    private Channel<RemoteProgress> Get((string, string) key) =>
        _channels.GetOrAdd(key, static _ => Channel.CreateBounded<RemoteProgress>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        }));

    private void Remove((string, string) key, Channel<RemoteProgress> channel) =>
        _channels.TryRemove(new KeyValuePair<(string, string), Channel<RemoteProgress>>(key, channel));

    public sealed class Publisher : IProgress<string>, IDisposable
    {
        private readonly OperationProgressHub _hub;
        private readonly (string, string) _key;
        private readonly Channel<RemoteProgress> _channel;

        internal Publisher(OperationProgressHub hub, (string, string) key, Channel<RemoteProgress> channel)
        {
            _hub = hub;
            _key = key;
            _channel = channel;
        }

        public void Report(string value) => _channel.Writer.TryWrite(RemoteProgress.Parse(value));

        public void Dispose()
        {
            _channel.Writer.TryComplete();
            _hub.Remove(_key, _channel);
        }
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
