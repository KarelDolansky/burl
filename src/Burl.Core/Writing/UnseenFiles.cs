using System.Security.Cryptography;
using System.Text;
using Burl.Core.Content;
using Burl.Core.Parsing;
using Burl.Core.Repositories;

namespace Burl.Core.Writing;

/// <summary>A tracked file that is gone because something git does not track stands in its place.</summary>
/// <param name="File">The tracked file.</param>
/// <param name="Obstacle">The file itself when it is a directory now, else what stands in place of one of its directories.</param>
/// <param name="IsMarked">git was told not to look at the file, so it does not see that the file is gone.</param>
internal sealed record DisplacedFile(string File, string Obstacle, bool IsMarked);

/// <summary>
/// Content of the working tree that git takes for a deleted or unchanged file. A command that writes the file destroys
/// it without a word, and no stash has it.
/// </summary>
/// <param name="Displaced">Tracked files with something else in their place, also a whole repository.</param>
/// <param name="Marked">Files with changes that <c>git update-index --assume-unchanged</c> hides.</param>
/// <param name="Skipped">Files with changes that <c>git update-index --skip-worktree</c> hides.</param>
internal sealed record UnseenFiles(IReadOnlyList<DisplacedFile> Displaced, IReadOnlyList<string> Marked, IReadOnlyList<string> Skipped)
{
    /// <summary>All files with changes that git does not see.</summary>
    public IEnumerable<string> Hidden => Marked.Concat(Skipped);

    private const string SubmoduleMode = "160000";
    private const char SkippedTag = 'S';

    /// <summary>Compares the working tree with the index, or with HEAD, whose files a hard reset writes.</summary>
    /// <param name="session">The write.</param>
    /// <param name="withHead">Compare with HEAD, which must have a commit.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    public static async Task<UnseenFiles> ReadAsync(WriteSession session, bool withHead, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> head = withHead ? ["HEAD"] : [];
        var replaced = session.ReadAsync(["diff", "--raw", "--no-abbrev", "-z", "--no-renames", "--diff-filter=DTU", .. head, "--"], cancellationToken);
        var listed = session.ReadAsync(["ls-files", "-v", "-s", "-z"], cancellationToken);
        await Task.WhenAll(replaced, listed);

        var workingTree = session.Repository.WorkingTree!;
        var index = ReadIndex(listed.Result.StandardOutput.Span);
        var marked = index.Where(entry => entry.IsMarked || entry.IsSkipped).ToList();
        var tracked = index.Select(entry => entry.Path).ToHashSet(StringComparer.Ordinal);
        var unseen = marked.Where(entry => entry.Mode != SubmoduleMode).Select(entry => entry.Path).ToHashSet(StringComparer.Ordinal);
        var displaced = GoneFiles(replaced.Result.StandardOutput.Span).Union(unseen, StringComparer.Ordinal)
            .Select(file => (File: file, Obstacle: ObstacleOf(workingTree, file)))
            .Where(found => found.Obstacle is not null && !IsTracked(workingTree, found.Obstacle, tracked))
            .Select(found => new DisplacedFile(found.File, found.Obstacle!, unseen.Contains(found.File)))
            .ToList();

        var changed = new List<IndexEntry>();
        foreach (var entry in marked.Where(entry => entry.Mode != SubmoduleMode && IsFile(workingTree, entry.Path)))
        {
            if (await IsChangedAsync(session, workingTree, entry, cancellationToken))
            {
                changed.Add(entry);
            }
        }

        return new UnseenFiles(
            displaced,
            [.. changed.Where(entry => entry.IsMarked).Select(entry => entry.Path)],
            [.. changed.Where(entry => !entry.IsMarked).Select(entry => entry.Path)]);
    }

    /// <summary>What stands in place of a file, unless that is a file too: a stash and git's comparisons see such a one.</summary>
    public static string? ObstacleOf(string workingTree, string file) =>
        FilesInTheWay.Find(workingTree, file) is { } found && (found != file || FileType.Of(Path.Combine(workingTree, file)) == FileKind.Directory) ? found : null;

    private static bool IsFile(string workingTree, string path) =>
        FileType.Of(Path.Combine(workingTree, path)) is FileKind.Regular or FileKind.SymbolicLink && FilesInTheWay.Find(workingTree, path) == path;

    private static bool IsTracked(string workingTree, string path, HashSet<string> tracked) =>
        FileType.Of(Path.Combine(workingTree, path)) == FileKind.Directory
            ? FilesInTheWay.IsDirectoryOfTrackedFiles(workingTree, path, tracked)
            : tracked.Contains(path);

    /// <summary>The paths of <c>--raw</c> that have no file: deleted, in conflict, or a repository of their own now.</summary>
    private static List<string> GoneFiles(ReadOnlySpan<byte> output)
    {
        var fields = Encoding.UTF8.GetString(output).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var files = new List<string>();
        for (var i = 0; i + 1 < fields.Length; i += 2)
        {
            var change = fields[i].Split(' ');
            if (change[4] != "T" || change[1] == SubmoduleMode)
            {
                files.Add(fields[i + 1]);
            }
        }

        return files;
    }

    /// <summary>
    /// Whether a file differs from the index. Content that is the same byte for byte is found here; for the rest git
    /// compares, with its filters and line endings, the object with the file, which passes by the mark.
    /// </summary>
    private static async Task<bool> IsChangedAsync(WriteSession session, string workingTree, IndexEntry entry, CancellationToken cancellationToken)
    {
        var location = Path.Combine(workingTree, entry.Path);
        try
        {
            if (FileType.Of(location) == FileKind.Regular && await ObjectIdOfAsync(location, entry.ObjectId.Length, cancellationToken) == entry.ObjectId)
            {
                return false;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Nobody can say that it is unchanged.
            return true;
        }

        var result = await session.ReadAsync(["diff", "--numstat", "-z", entry.ObjectId, "--", entry.Path], cancellationToken);
        return !result.StandardOutput.IsEmpty;
    }

    private static async Task<string> ObjectIdOfAsync(string location, int length, CancellationToken cancellationToken)
    {
        await using var stream = File.Open(location, new FileStreamOptions { Share = FileShare.ReadWrite | FileShare.Delete, Options = FileOptions.Asynchronous | FileOptions.SequentialScan });
        using var hash = IncrementalHash.CreateHash(length == SHA256.HashSizeInBytes * 2 ? HashAlgorithmName.SHA256 : HashAlgorithmName.SHA1);
        hash.AppendData(Encoding.ASCII.GetBytes($"blob {stream.Length}\0"));
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            hash.AppendData(buffer, 0, read);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>
    /// Reads <c>&lt;tag&gt; &lt;mode&gt; &lt;object&gt; &lt;stage&gt; TAB &lt;path&gt;</c>, each ended by NUL. The tag of a file marked with
    /// <c>--assume-unchanged</c> is lower case.
    /// </summary>
    private static List<IndexEntry> ReadIndex(ReadOnlySpan<byte> output)
    {
        var entries = new List<IndexEntry>();
        foreach (var line in Encoding.UTF8.GetString(output).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = line.IndexOf('\t', StringComparison.Ordinal);
            var fields = tab < 0 ? [] : line[..tab].Split(' ');
            entries.Add(fields is [{ Length: 1 } tag, var mode, var id, _]
                ? new IndexEntry(line[(tab + 1)..], mode, id, char.IsAsciiLetterLower(tag[0]), tag[0] == SkippedTag)
                : throw new GitOutputException($"git ls-files printed '{line}' instead of a tag, mode, object, stage and path."));
        }

        return entries;
    }

    private readonly record struct IndexEntry(string Path, string Mode, string ObjectId, bool IsMarked, bool IsSkipped);
}
