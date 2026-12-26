using System.Text;
using Burl.Core.Content;
using Burl.Core.Git;
using Burl.Core.Storage;
using Burl.Core.Writing;

namespace Burl.Core.Stashes;

/// <summary>
/// Writes the contents of changed files to the repository right before a stash. git reads the files, writes their contents
/// one by one, each until it is on the disk, and then sets the files back without another look at them. What an editor
/// saves in the meantime is neither in the file nor in the stash. git does not write a content again that is there, so
/// that time gets as short as git can make it.
/// </summary>
internal static class StashedContents
{
    /// <summary>git writes a larger file (<c>core.bigFileThreshold</c>) again even when its content is there.</summary>
    private const long LargeFile = 512L * 1024 * 1024;

    /// <param name="session">The write.</param>
    /// <param name="workingTree">The directory the files are relative to.</param>
    /// <param name="files">Changed, deleted and untracked files.</param>
    /// <param name="areAll">No other files are changed.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <exception cref="IOException">The disk reported an error.</exception>
    public static async Task WriteAheadAsync(WriteSession session, string workingTree, IReadOnlyList<string> files, bool areAll, CancellationToken cancellationToken)
    {
        string[] contents = [.. files.Where(file => IsWrittenAhead(workingTree, file))];
        var written = await session.RequiredFilters.WithoutFilteredAsync(session, contents, cancellationToken);
        if (written.Count > 0)
        {
            await WriteAsync(session, written, cancellationToken);
        }

        // For the trees git reads all files again, also those that were left out for a filter or for their size.
        if (areAll && written.Count == contents.Length && !files.Any(file => IsLarge(workingTree, file)))
        {
            await TreesAhead.WriteStashAsync(session, files, cancellationToken);
        }
    }

    private static async Task WriteAsync(WriteSession session, IReadOnlyList<string> written, CancellationToken cancellationToken)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(string.Concat(written.Select(file => file + '\n'))));
        try
        {
            await session.RunAsync(
                ["hash-object", "-w", "--stdin-paths"],
                WriteInput.None with { StandardInput = input, WritesManyObjects = written.Count >= DiskFlush.ManyFiles, IgnoresOutput = true },
                cancellationToken);
        }
        catch (GitCommandFailedException)
        {
            // The stash writes the rest itself, or fails for the same reason and says so.
        }
    }

    /// <summary>git follows links, waits at a FIFO, and takes one name per line, in quotes when it starts with one.</summary>
    private static bool IsWrittenAhead(string workingTree, string file)
    {
        var location = Path.Combine(workingTree, file);
        return file[0] != '"' && file.IndexOfAny(['\n', '\r']) < 0
            && FileType.Of(location) == FileKind.Regular
            && FilesInTheWay.Find(workingTree, file) == file
            && !IsLarge(workingTree, file);
    }

    private static bool IsLarge(string workingTree, string file) => new FileInfo(Path.Combine(workingTree, file)) is { Exists: true, Length: >= LargeFile };
}
