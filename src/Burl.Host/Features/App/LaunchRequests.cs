using Burl.Host.Cli;

namespace Burl.Host.Features.App;

/// <summary>A repository the UI should open because Burl was started for it.</summary>
/// <param name="Path">Absolute directory or file inside the repository.</param>
/// <param name="IsExplicit">
/// The path was given on the command line. An implicit request (the current directory of a launch without a path)
/// is dropped by the UI when the directory is not a repository.
/// </param>
public sealed record LaunchRequest(string Path, bool IsExplicit);

/// <summary>Launch requests waiting for the UI to take them.</summary>
internal sealed class LaunchRequests
{
    private readonly Lock _lock = new();
    private readonly List<LaunchRequest> _pending = [];

    public LaunchRequests(LaunchOptions options)
    {
        _pending.Add(options.Path is { } path
            ? new LaunchRequest(path, IsExplicit: true)
            : new LaunchRequest(Environment.CurrentDirectory, IsExplicit: false));
    }

    public void Add(LaunchRequest request)
    {
        lock (_lock)
        {
            _pending.Add(request);
        }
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
