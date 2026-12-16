using Burl.Host.Cli;

namespace Burl.Host.Features.App;

/// <summary>A repository the UI should open because Burl was started for it.</summary>
/// <param name="Path">Absolute directory or file inside the repository.</param>
/// <param name="IsExplicit">
/// The path was given on the command line. An implicit request (the current directory of a launch without a path)
/// is dropped by the UI when the directory is not a repository.
/// </param>
public sealed record LaunchRequest(string Path, bool IsExplicit)
{
    /// <summary>The request of a launch: its path, or else the current directory.</summary>
    public static LaunchRequest For(LaunchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Path is { } path
            ? new LaunchRequest(path, IsExplicit: true)
            : new LaunchRequest(Environment.CurrentDirectory, IsExplicit: false);
    }
}

/// <summary>Launch requests waiting for the UI to take them: this launch's own, then forwarded ones.</summary>
internal sealed class LaunchRequests
{
    private readonly Lock _lock = new();
    private readonly List<LaunchRequest> _pending = [];
    private readonly AppNotifications _notifications;

    public LaunchRequests(LaunchOptions options, AppNotifications notifications)
    {
        _pending.Add(LaunchRequest.For(options));
        _notifications = notifications;
    }

    /// <summary>Queues a forwarded request and tells the UI to take it.</summary>
    public void Add(LaunchRequest request)
    {
        lock (_lock)
        {
            _pending.Add(request);
        }

        _notifications.Publish(AppNotifications.LaunchRequested);
    }

    /// <summary>Returns the pending requests, oldest first, and forgets them.</summary>
    public IReadOnlyList<LaunchRequest> TakeAll()
    {
        lock (_lock)
        {
            LaunchRequest[] taken = [.. _pending];
            _pending.Clear();
            return taken;
        }
    }
}
