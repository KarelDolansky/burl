using System.Threading.Channels;

namespace Burl.Host.Features.App;

/// <summary>Application-wide notifications for the UI (<c>GET /api/app/events</c>).</summary>
internal sealed class AppNotifications
{
    public const string LaunchRequested = "launch-requested";
    public const string CloseRequested = "close-requested";
    public const string UpdateChanged = "update-changed";
    public const string DamagedFilesChanged = "damaged-files-changed";

    private readonly Lock _lock = new();
    private readonly List<Channel<string>> _subscribers = [];

    public Subscription Subscribe()
    {
        var channel = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
        lock (_lock)
        {
            _subscribers.Add(channel);
        }

        return new Subscription(channel.Reader, () =>
        {
            lock (_lock)
            {
                _subscribers.Remove(channel);
            }

            channel.Writer.TryComplete();
        });
    }

    /// <returns>The number of subscribers that received it.</returns>
    public int Publish(string name)
    {
        lock (_lock)
        {
            foreach (var subscriber in _subscribers)
            {
                subscriber.Writer.TryWrite(name);
            }

            return _subscribers.Count;
        }
    }

    /// <summary>Notification names in publishing order; disposing it unsubscribes.</summary>
    public sealed class Subscription(ChannelReader<string> names, Action unsubscribe) : IDisposable
    {
        public ChannelReader<string> Names { get; } = names;

        public void Dispose() => unsubscribe();
    }
}
