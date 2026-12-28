using System.Text;
using Burl.Core.Git;
using Burl.Core.Storage;

namespace Burl.Core.Writing;

/// <summary>
/// Writes the trees of a commit or stash before git makes it. git writes one for each directory with a change and for all
/// of its parents, each until it is on the disk. It does not write a tree again that is there, so many of them are written
/// here, and reach the disk with one flush before anything names them.
/// </summary>
internal static class TreesAhead
{
    /// <summary>Writes the trees of what is staged.</summary>
    /// <param name="session">The write.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <exception cref="IOException">The disk reported an error.</exception>
    public static async Task WriteStagedAsync(WriteSession session, CancellationToken cancellationToken)
    {
        if (!session.Durability.FlushesAfterMany)
        {
            return;
        }

        // Without naming HEAD, because a branch can have no commits yet.
        var staged = await session.ReadAsync(["diff", "--cached", "--name-only", "-z", "--no-renames", "--"], cancellationToken);
        await WriteAsync(session, ["write-tree"], Encoding.Latin1.GetString(staged.StandardOutput.Span).Split('\0'), cancellationToken);
    }

    /// <summary>Writes the trees of a stash of all changes. Their contents should be there already.</summary>
    /// <param name="session">The write.</param>
    /// <param name="files">The changed files.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <exception cref="IOException">The disk reported an error.</exception>
    public static async Task WriteStashAsync(WriteSession session, IReadOnlyList<string> files, CancellationToken cancellationToken)
    {
        if (session.Durability.FlushesAfterMany)
        {
            await WriteAsync(session, ["stash", "create"], files, cancellationToken);
        }
    }

    private static async Task WriteAsync(WriteSession session, string[] command, IReadOnlyList<string> files, CancellationToken cancellationToken)
    {
        if (!AreInManyDirectories(files))
        {
            return;
        }

        try
        {
            await session.RunAsync(command, WriteInput.None with { WritesManyObjects = true }, cancellationToken);
        }
        catch (GitCommandFailedException)
        {
            // The commit or stash writes them itself, or fails for the same reason and says so.
        }
    }

    private static bool AreInManyDirectories(IReadOnlyList<string> files)
    {
        var directories = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            for (var end = file.LastIndexOf('/'); end > 0 && directories.Add(file[..end]); end = file.LastIndexOf('/', end - 1))
            {
                if (directories.Count == DiskFlush.ManyFiles)
                {
                    return true;
                }
            }
        }

        return false;
    }
}
