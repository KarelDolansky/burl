using System.Text;
using Burl.Core.Content;
using Burl.Core.Files;

namespace Burl.Core.Writing;

/// <param name="Paths">The paths that have to be left out.</param>
/// <param name="Names">All names of the first file among them.</param>
public sealed record CollidingPaths(IReadOnlyList<string> Paths, IReadOnlyList<string> Names)
{
    public static readonly CollidingPaths None = new([], []);
}

/// <summary>
/// Tracked files that are one file in the working tree, because the disk does not tell upper and lower case apart: a
/// repository from Linux can have <c>A.txt</c> and <c>a.txt</c>. git shows the content of that file as a change of the
/// other one, and stores it under either name, whichever it was asked for.
/// </summary>
internal sealed class CollidingNames
{
    /// <summary>An index ends with a checksum of at least this length.</summary>
    private const int ChecksumLength = 20;

    /// <summary>The checksum of the last index that had no such names; git can be told to leave it out.</summary>
    private volatile string? _clean;

    /// <param name="session">The write.</param>
    /// <param name="paths">Files and directories to be staged.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns>Those of the paths that are such a file or have one in them.</returns>
    public async Task<CollidingPaths> FindAsync(WriteSession session, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        var workingTree = session.Repository.CommandDirectory;
        if (!Path.Exists(Path.Combine(workingTree, ".GIT")))
        {
            return CollidingPaths.None;
        }

        var checksum = await ReadChecksumAsync(session, cancellationToken);
        if (checksum is not null && checksum == _clean)
        {
            return CollidingPaths.None;
        }

        var index = await session.ReadAsync(["ls-files", "-z"], cancellationToken);
        var colliding = Encoding.UTF8.GetString(index.StandardOutput.Span)
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal)
            .GroupBy(name => name, StringComparer.OrdinalIgnoreCase)
            .Select(names => names.ToList())
            .Where(names => names.Count > 1 && names.Skip(1).All(name => IsSameFile(workingTree, names[0], name)))
            .ToList();
        _clean = colliding.Count == 0 ? checksum : null;
        var existing = colliding.Where(names => FileType.Of(Path.Combine(workingTree, names[0])) != FileKind.Missing).ToList();
        var found = paths.Where(path => existing.Any(names => names.Any(name => IsAt(name, path)))).ToList();
        return found.Count == 0 ? CollidingPaths.None : new CollidingPaths(found, existing.First(names => names.Any(name => IsAt(name, found[0]))));
    }

    /// <summary>
    /// Call it after files of the working tree were added to the index that <see cref="FindAsync"/> looked at. Two names
    /// cannot get different contents that way.
    /// </summary>
    public async Task StayCleanAsync(WriteSession session, CancellationToken cancellationToken)
    {
        if (_clean is not null)
        {
            _clean = await ReadChecksumAsync(session, cancellationToken);
        }
    }

    /// <summary>Whether a file is a path or is in it.</summary>
    private static bool IsAt(string file, string path) =>
        file.StartsWith(path, StringComparison.Ordinal) && (file.Length == path.Length || file[path.Length] == '/');

    /// <summary>A single directory can tell letter case apart on a disk that does not (<c>fsutil file setCaseSensitiveInfo</c>, WSL).</summary>
    private static bool IsSameFile(string workingTree, string one, string other)
    {
        var (names, others) = (one.Split('/'), other.Split('/'));
        var depth = names.Zip(others).TakeWhile(pair => pair.First == pair.Second).Count();
        var directory = Path.Combine([workingTree, .. names[..depth]]);
        if (!Directory.Exists(directory))
        {
            return true;
        }

        var existing = Directory.EnumerateFileSystemEntries(directory).Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
        return !existing.Contains(names[depth]) || !existing.Contains(others[depth]);
    }

    /// <returns><see langword="null"/> when there is no index or no checksum in it.</returns>
    private static async Task<string?> ReadChecksumAsync(WriteSession session, CancellationToken cancellationToken)
    {
        await using var index = SharedFileReader.TryOpen(Path.Combine(session.Repository.GitDirectory, "index"));
        if (index is null || index.Length < ChecksumLength)
        {
            return null;
        }

        var checksum = new byte[ChecksumLength];
        index.Seek(-ChecksumLength, SeekOrigin.End);
        await index.ReadExactlyAsync(checksum, cancellationToken);
        return checksum.AsSpan().ContainsAnyExcept((byte)0) ? Convert.ToHexString(checksum) : null;
    }
}
