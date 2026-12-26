using System.Text;
using Burl.Core.Content;
using Burl.Core.Files;
using Burl.Core.Git;

namespace Burl.Core.Writing;

/// <summary>What must not be staged, because git would store it as something else than it is.</summary>
/// <param name="Colliding">Files that have several names in the index.</param>
/// <param name="Renamed">Files that the index has under a name in other letter case.</param>
/// <param name="BrokenLinks">Links that this computer has as text files, with a content that is no path.</param>
public sealed record FilesLeftOut(CollidingPaths Colliding, RenamedPaths Renamed, IReadOnlyList<string> BrokenLinks)
{
    public static readonly FilesLeftOut None = new(CollidingPaths.None, RenamedPaths.None, []);

    public IReadOnlyList<string> Paths => [.. Colliding.Paths.Concat(Renamed.Paths).Concat(BrokenLinks).Distinct(StringComparer.Ordinal)];
}

/// <param name="Paths">The paths that have to be left out.</param>
/// <param name="Names">All names of the first file among them.</param>
public sealed record CollidingPaths(IReadOnlyList<string> Paths, IReadOnlyList<string> Names)
{
    public static readonly CollidingPaths None = new([], []);
}

/// <param name="Paths">The paths that have to be left out.</param>
/// <param name="First">The first file among them.</param>
public sealed record RenamedPaths(IReadOnlyList<string> Paths, RenamedInCaseFile? First)
{
    public static readonly RenamedPaths None = new([], First: null);
}

/// <summary>
/// Finds files that git would store wrong without a word:
/// <list type="bullet">
/// <item>Several files that are one in the working tree, because the disk does not tell upper and lower case apart: a
/// repository from Linux can have <c>A.txt</c> and <c>a.txt</c>. git shows the content of that file as a change of the
/// other one, and stores it under either name, whichever it was asked for.</item>
/// <item>A file whose new name differs from the tracked one only in letter case (<see cref="RenamedInCase"/>). git would
/// store it under both.</item>
/// <item>Links in a working tree that has them as text files with the path they lead to (<c>core.symlinks=false</c>, usual
/// on Windows). git stores whatever such a file has as that path.</item>
/// </list>
/// </summary>
internal sealed class UnstorableFiles
{
    private const string LinkMode = "120000 ";

    /// <summary>The longest path of a link on Linux.</summary>
    private const int MaxLinkLength = 4095;

    /// <summary>An index ends with a checksum of at least this length.</summary>
    private const int ChecksumLength = 20;

    /// <summary>The last index that had no colliding names; git can be told to leave its checksum out.</summary>
    private volatile KnownIndex? _known;

    /// <param name="session">The write.</param>
    /// <param name="paths">Files and directories to be staged.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns>Those of the paths that are such a file or have one in them.</returns>
    public async Task<FilesLeftOut> FindAsync(WriteSession session, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        var workingTree = session.Repository.CommandDirectory;
        var ignoresCase = IgnoresCase(workingTree);
        if (!ignoresCase && !session.HasLinksAsFiles)
        {
            return FilesLeftOut.None;
        }

        var checksum = await ReadChecksumAsync(session, cancellationToken);
        if (checksum is not null && _known is { } known && known.Checksum == checksum)
        {
            return new FilesLeftOut(
                CollidingPaths.None,
                await FindRenamedAsync(session, ignoresCase, [], paths, cancellationToken),
                await FindBrokenAsync(workingTree, known.Links, paths, cancellationToken));
        }

        var index = await session.ReadAsync(["ls-files", "--stage", "-z"], cancellationToken);
        var entries = Encoding.UTF8.GetString(index.StandardOutput.Span).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var links = session.HasLinksAsFiles ? LinksOf(entries) : [];
        var colliding = ignoresCase ? CollidingOf(workingTree, entries) : [];
        _known = checksum is not null && colliding.Count == 0 ? new KnownIndex(checksum, links) : null;
        return new FilesLeftOut(
            FindColliding(workingTree, colliding, paths),
            await FindRenamedAsync(session, ignoresCase, colliding, paths, cancellationToken),
            await FindBrokenAsync(workingTree, links, paths, cancellationToken));
    }

    /// <summary>
    /// Call it after paths were added to the index that <see cref="FindAsync"/> looked at, without those that it found. The
    /// others cannot bring names that collide, but they can change which links there are.
    /// </summary>
    public async Task StayKnownAsync(WriteSession session, IReadOnlyList<string> added, CancellationToken cancellationToken)
    {
        if (_known is not { } known)
        {
            return;
        }

        var workingTree = session.Repository.CommandDirectory;
        var hasOtherLinks = session.HasLinksAsFiles
            && added.Any(path => known.Links.Any(link => IsAt(link.Path, path))
                || FileType.Of(Path.Combine(workingTree, path)) is not (FileKind.Regular or FileKind.Missing));
        _known = !hasOtherLinks && await ReadChecksumAsync(session, cancellationToken) is { } checksum ? known with { Checksum = checksum } : null;
    }

    /// <summary>Whether the disk finds a file under a name in other letter case too.</summary>
    internal static bool IgnoresCase(string workingTree) => Path.Exists(Path.Combine(workingTree, ".GIT"));

    /// <param name="session">The write.</param>
    /// <param name="ignoresCase">Whether the disk does.</param>
    /// <param name="colliding">The groups of names in the index that are one file. They are no new names.</param>
    /// <param name="paths">Files and directories to be staged.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    private static async Task<RenamedPaths> FindRenamedAsync(
        WriteSession session, bool ignoresCase, List<List<string>> colliding, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        if (!ignoresCase)
        {
            return RenamedPaths.None;
        }

        var workingTree = session.Repository.CommandDirectory;
        var directories = paths.Where(path => FileType.Of(Path.Combine(workingTree, path)) == FileKind.Directory).ToList();
        var files = paths.Except(directories, StringComparer.Ordinal).ToList();
        foreach (var batch in PathBatches.Split(directories))
        {
            var others = await session.ReadAsync(["ls-files", "--others", "--exclude-standard", "-z", "--", .. batch], cancellationToken);
            files.AddRange(Encoding.UTF8.GetString(others.StandardOutput.Span).Split('\0', StringSplitOptions.RemoveEmptyEntries));
        }

        var renamed = await RenamedInCase.FindUntrackedAsync(session, files.Except(colliding.SelectMany(names => names), StringComparer.Ordinal), cancellationToken);
        var found = paths.Where(path => renamed.Any(file => IsAt(file.Path, path))).ToList();
        return found.Count == 0 ? RenamedPaths.None : new RenamedPaths(found, renamed.First(file => IsAt(file.Path, found[0])));
    }

    /// <summary>The groups of names that are one file.</summary>
    private static List<List<string>> CollidingOf(string workingTree, IEnumerable<string> entries) =>
        [.. entries
            .Select(PathOf)
            .Distinct(StringComparer.Ordinal)
            .GroupBy(name => name, StringComparer.OrdinalIgnoreCase)
            .Select(names => names.ToList())
            .Where(names => names.Count > 1 && names.Skip(1).All(name => IsSameFile(workingTree, names[0], name)))];

    private static CollidingPaths FindColliding(string workingTree, List<List<string>> colliding, IReadOnlyList<string> paths)
    {
        var existing = colliding.Where(names => FileType.Of(Path.Combine(workingTree, names[0])) != FileKind.Missing).ToList();
        var found = paths.Where(path => existing.Any(names => names.Any(name => IsAt(name, path)))).ToList();
        return found.Count == 0 ? CollidingPaths.None : new CollidingPaths(found, existing.First(names => names.Any(name => IsAt(name, found[0]))));
    }

    /// <summary>A file in conflict has several entries; git takes the kind of our version then, or of the common one.</summary>
    private static List<Link> LinksOf(IEnumerable<string> entries) =>
        [.. entries
            .Where(entry => entry.StartsWith(LinkMode, StringComparison.Ordinal) || StageOf(entry) != '0')
            .GroupBy(PathOf, StringComparer.Ordinal)
            .Select(versions => versions.FirstOrDefault(entry => StageOf(entry) == '2') ?? versions.First())
            .Where(entry => entry.StartsWith(LinkMode, StringComparison.Ordinal))
            .Select(entry => new Link(PathOf(entry), entry.Split(' ')[1]))];

    private static async Task<IReadOnlyList<string>> FindBrokenAsync(
        string workingTree, IReadOnlyList<Link> links, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        var broken = new List<string>();
        foreach (var link in links.Where(link => paths.Any(path => IsAt(link.Path, path))))
        {
            if (await IsBrokenAsync(Path.Combine(workingTree, link.Path), link.ObjectId, cancellationToken))
            {
                broken.Add(link.Path);
            }
        }

        return broken.Count == 0 ? [] : [.. paths.Where(path => broken.Any(file => IsAt(file, path)))];
    }

    /// <summary>Whether a file has another content than the index, and it cannot be the path of a link.</summary>
    private static async Task<bool> IsBrokenAsync(string location, string objectId, CancellationToken cancellationToken)
    {
        if (FileType.Of(location) != FileKind.Regular)
        {
            return false;
        }

        var isPath = new FileInfo(location).Length is > 0 and <= MaxLinkLength
            && !(await File.ReadAllBytesAsync(location, cancellationToken)).AsSpan().ContainsAny((byte)'\n', (byte)'\r', (byte)0);
        return !isPath && await FileObjectId.OfAsync(location, objectId.Length, cancellationToken) != objectId;
    }

    /// <param name="entry">An entry of <c>ls-files --stage</c>: <c>&lt;mode&gt; &lt;object&gt; &lt;stage&gt;\t&lt;path&gt;</c>.</param>
    private static string PathOf(string entry) => entry[(entry.IndexOf('\t', StringComparison.Ordinal) + 1)..];

    private static char StageOf(string entry) => entry[entry.IndexOf('\t', StringComparison.Ordinal) - 1];

    /// <summary>Whether a file is a path or is in it.</summary>
    private static bool IsAt(string file, string path) =>
        file.StartsWith(path, StringComparison.Ordinal) && (file.Length == path.Length || file[path.Length] == '/');

    /// <summary>A single directory can tell letter case apart on a disk that does not (<c>fsutil file setCaseSensitiveInfo</c>, WSL).</summary>
    internal static bool IsSameFile(string workingTree, string one, string other)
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

    /// <param name="Checksum">The checksum at the end of the file.</param>
    /// <param name="Links">The links in it, when the working tree has them as files.</param>
    private sealed record KnownIndex(string Checksum, IReadOnlyList<Link> Links);

    private sealed record Link(string Path, string ObjectId);
}
