using System.Collections.Concurrent;

namespace Burl.Core.Files;

/// <summary>What is at a path.</summary>
public enum PathKind
{
    /// <summary>Nothing, but its drive is there.</summary>
    Missing,

    /// <summary>Nothing, because its drive is not connected. Only Windows tells: elsewhere a drive is a directory.</summary>
    DriveMissing,

    File,

    Directory,
}

/// <summary>Tells what is at a path that may be on a drive without a connection.</summary>
public interface IPathProbe
{
    /// <param name="path">An absolute path on this computer.</param>
    /// <param name="limit">Longest wait for the drive.</param>
    /// <param name="cancellationToken">Ends the waiting.</param>
    /// <exception cref="DriveNotRespondingException">The drive gave no answer within <paramref name="limit"/>.</exception>
    Task<PathKind> LookAsync(string path, TimeSpan limit, CancellationToken cancellationToken);
}

/// <inheritdoc cref="IPathProbe"/>
public sealed class PathProbe(TimeProvider time) : IPathProbe
{
    /// <summary>One per path, so that asking again about a path on a dead drive takes no other thread.</summary>
    private readonly ConcurrentDictionary<string, DriveLook<PathKind>> _looks = new(StringComparer.Ordinal);

    public Task<PathKind> LookAsync(string path, TimeSpan limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        return _looks.GetOrAdd(path, _ => new DriveLook<PathKind>(path, () => KindOf(path), time)).RunAsync(limit, cancellationToken);
    }

    private static PathKind KindOf(string path) => path switch
    {
        _ when Directory.Exists(path) => PathKind.Directory,
        _ when File.Exists(path) => PathKind.File,
        _ when OperatingSystem.IsWindows() && Path.GetPathRoot(path) is { Length: > 0 } drive && !Directory.Exists(drive) => PathKind.DriveMissing,
        _ => PathKind.Missing,
    };
}
