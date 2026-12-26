using System.Collections.Concurrent;
using System.Text;
using Burl.Core.Content;
using Burl.Core.Files;
using Burl.Core.Git;
using Burl.Core.Parsing;
using Burl.Core.Storage;

namespace Burl.Core.Writing;

/// <summary>
/// Files that do not come back from the repository as they are, because a filter (<c>filter.&lt;name&gt;.clean</c>) changes
/// what git stores: one can leave out the results of a notebook or a password. git says nothing of it.
/// </summary>
internal static class FilteredAway
{
    private const string GitLfs = "lfs";
    private const int AtOnce = 4;

    /// <summary>Larger files are not compared; both forms are in memory for that.</summary>
    private const long LargeFile = 256L * 1024 * 1024;

    /// <summary>Checks the changed files that git is going to store and then to set back.</summary>
    /// <param name="session">The write.</param>
    /// <param name="files">Changed, deleted and untracked files.</param>
    /// <param name="head">What HEAD has of them.</param>
    /// <param name="byUser">The user makes the stash and can agree to it.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilteredAwayException">Some of them would come back without a part.</exception>
    public static async Task EnsureNoneAsync(
        WriteSession session, IEnumerable<string> files, IReadOnlyList<WrittenContent> head, bool byUser, CancellationToken cancellationToken)
    {
        if (await FindAsync(session, files, head, cancellationToken) is { Count: > 0 } found)
        {
            throw new FilteredAwayException(found, byUser);
        }
    }

    private static async Task<IReadOnlyList<string>> FindAsync(
        WriteSession session, IEnumerable<string> files, IReadOnlyList<WrittenContent> head, CancellationToken cancellationToken)
    {
        var filters = session.LineEndings.Filters.Where(filter => filter != GitLfs).ToHashSet(StringComparer.Ordinal);
        if (filters.Count == 0)
        {
            return [];
        }

        var attributes = await GitAttributes.ReadAsync(session, files.Where(file => IsCompared(LocationOf(session, file), file)), commit: null, cancellationToken);
        string[] filtered = [.. attributes.Where(file => filters.Contains(file.Value["filter"])).Select(file => file.Key)];
        var stored = await StoreAsync(session, filtered, cancellationToken);
        var changed = new ConcurrentBag<string>();
        await Parallel.ForEachAsync(
            await WithoutUnchangedAsync(session, stored, head, cancellationToken),
            new ParallelOptions { MaxDegreeOfParallelism = AtOnce, CancellationToken = cancellationToken },
            async (file, token) =>
            {
                if (!await ComesBackAsync(session, file.Path, file.Id, token))
                {
                    changed.Add(file.Path);
                }
            });
        return [.. changed.Order(StringComparer.Ordinal)];
    }

    /// <summary><c>hash-object</c> takes one name per line, in quotes when it starts with one, and <c>cat-file</c> the same without quotes.</summary>
    private static bool IsCompared(string location, string file) =>
        file[0] != '"' && file.IndexOfAny(['\n', '\r']) < 0
        && FileType.Of(location) == FileKind.Regular
        && new FileInfo(location) is { Exists: true, Length: < LargeFile };

    /// <returns>The files with the ids of their contents; none when git cannot store one, which the write then says itself.</returns>
    private static async Task<IReadOnlyList<(string Path, string Id)>> StoreAsync(WriteSession session, string[] files, CancellationToken cancellationToken)
    {
        if (files.Length == 0)
        {
            return [];
        }

        using var input = new MemoryStream(Encoding.UTF8.GetBytes(string.Concat(files.Select(file => file + '\n'))));
        try
        {
            var stored = await session.RunAsync(
                ["hash-object", "-w", "--stdin-paths"],
                WriteInput.None with { StandardInput = input, WritesManyObjects = files.Length >= DiskFlush.ManyFiles },
                cancellationToken);
            return [.. files.Zip(Encoding.ASCII.GetString(stored.StandardOutput.Span).Split('\n', StringSplitOptions.RemoveEmptyEntries))];
        }
        catch (GitCommandFailedException)
        {
            return [];
        }
    }

    /// <summary>
    /// Leaves out the files that git does not take for changed, although their time or what the filter leaves out has
    /// changed: it does not touch them. Before 2.98 it takes a file for changed as soon as its size has changed.
    /// </summary>
    private static async Task<IEnumerable<(string Path, string Id)>> WithoutUnchangedAsync(
        WriteSession session, IReadOnlyList<(string Path, string Id)> stored, IReadOnlyList<WrittenContent> head, CancellationToken cancellationToken)
    {
        var known = head.Select(content => (content.Path, content.ObjectId)).ToHashSet();
        if (!stored.Any(known.Contains))
        {
            return stored;
        }

        var status = await session.ReadAsync(["status", "--porcelain=v2", "-z", "--untracked-files=no", "--no-renames"], cancellationToken);
        var changed = StatusParser.Parse(status.StandardOutput.Span).Entries.Select(entry => entry.Path).ToHashSet(StringComparer.Ordinal);
        return stored.Where(file => !known.Contains(file) || changed.Contains(file.Path));
    }

    private static async Task<bool> ComesBackAsync(WriteSession session, string file, string id, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new MemoryStream(Encoding.UTF8.GetBytes($"{id} {file}\n"));
            var written = await session.ConvertAsync(
                ["cat-file", "--batch", "--filters"], WriteInput.None with { StandardInput = request }, cancellationToken);

            // <id> <type> <size> LF <content> LF
            var output = written.StandardOutput;
            var content = output[(output.Span.IndexOf((byte)'\n') + 1)..^1];
            var bytes = await File.ReadAllBytesAsync(LocationOf(session, file), cancellationToken);
            return AreSameLines(content.Span, bytes);
        }
        catch (Exception exception) when (exception is GitCommandFailedException or FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
    }

    /// <summary>Compares contents without the carriage returns before line feeds, which git may add or remove too.</summary>
    private static bool AreSameLines(ReadOnlySpan<byte> one, ReadOnlySpan<byte> other)
    {
        while (true)
        {
            var same = one.CommonPrefixLength(other);
            one = one[same..];
            other = other[same..];
            if (one.IsEmpty && other.IsEmpty)
            {
                return true;
            }

            if (one.StartsWith("\r\n"u8) && other.StartsWith("\n"u8))
            {
                one = one[1..];
            }
            else if (other.StartsWith("\r\n"u8) && one.StartsWith("\n"u8))
            {
                other = other[1..];
            }
            else
            {
                return false;
            }
        }
    }

    private static string LocationOf(WriteSession session, string file) => Path.Combine(session.Repository.WorkingTree!, file);
}

/// <summary>A filter leaves out or changes a part of files, and a stash would bring them back without it; nothing was done.</summary>
/// <param name="paths">The files.</param>
/// <param name="byUser">The user makes the stash and can agree to it; otherwise git would put the changes aside for another operation.</param>
public sealed class FilteredAwayException(IReadOnlyList<string> paths, bool byUser)
    : Exception($"Nothing was done: a filter in the configuration of git changes {FilesInTheWayException.Name(paths)} when git stores {Them(paths)}, for example to leave out the results of a notebook or a password. {(byUser ? $"The stash would bring {Them(paths)} back without that." : $"git would put your changes aside and bring {Them(paths)} back without that. Stash or commit your changes first, then try again.")}")
{
    public IReadOnlyList<string> Paths => paths;

    private static string Them(IReadOnlyList<string> paths) => paths.Count == 1 ? "it" : "them";
}
