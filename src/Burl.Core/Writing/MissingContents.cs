using System.Globalization;
using System.Text;
using Burl.Core.Git;
using Burl.Core.Repositories;

namespace Burl.Core.Writing;

/// <summary>
/// Makes sure that the repository has the contents that a write needs, and those that it replaces. git finds out what is
/// missing only after it has deleted files, and does not look at all whether it has the content of a file that it deletes:
/// after a power failure the object can be damaged, and the file the only copy. A partial clone downloads what is missing.
/// </summary>
internal static class MissingContents
{
    /// <summary>The fetch that git itself starts for missing objects: the remote is told nothing about what is here.</summary>
    private static readonly KeyValuePair<string, string> NoNegotiation = new("fetch.negotiationAlgorithm", "noop");

    /// <param name="session">The write.</param>
    /// <param name="needed">What git reads.</param>
    /// <param name="replaced">What the files have that git replaces or deletes.</param>
    /// <param name="cancellationToken">Cancels the check and the download.</param>
    /// <returns>The sizes of the contents by object id.</returns>
    /// <exception cref="DamagedContentsException">Some of them cannot be read.</exception>
    /// <exception cref="ContentsNotDownloadedException">Some of the needed ones cannot be downloaded.</exception>
    public static async Task<IReadOnlyDictionary<string, long>> EnsureHereAsync(
        WriteSession session,
        IReadOnlyList<WrittenContent> needed,
        IReadOnlyList<WrittenContent> replaced,
        CancellationToken cancellationToken)
    {
        var sizes = await ReadSizesAsync(session, needed.Concat(replaced).Select(content => content.ObjectId), cancellationToken);
        var damaged = needed.Concat(replaced).Where(content => !sizes.ContainsKey(content.ObjectId) && !IsPromised(content)).ToList();
        if (damaged.Count > 0)
        {
            throw new DamagedContentsException([.. damaged.Select(content => content.Path).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]);
        }

        var promised = needed.Select(content => content.ObjectId).Where(id => !sizes.ContainsKey(id)).Distinct(StringComparer.Ordinal).ToList();
        if (promised.Count > 0)
        {
            await FetchAsync(session, promised, cancellationToken);
            foreach (var (id, size) in await ReadSizesAsync(session, promised, cancellationToken))
            {
                sizes[id] = size;
            }
        }

        return sizes;

        bool IsPromised(WrittenContent content) => session.Repository.IsPartialClone && !session.Objects.Contains(content.ObjectId);
    }

    /// <summary>The sizes of the objects by their ids, without those that git cannot read.</summary>
    public static async Task<Dictionary<string, long>> ReadSizesAsync(WriteSession session, IEnumerable<string> objectIds, CancellationToken cancellationToken)
    {
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        var distinct = objectIds.Distinct(StringComparer.Ordinal).ToList();
        if (distinct.Count == 0)
        {
            return sizes;
        }

        using var input = Lines(distinct);
        var result = await session.ReadAsync(["cat-file", "--batch-check"], input, cancellationToken);

        // <id> SP <type> SP <size>, or <id> SP missing.
        foreach (var line in Encoding.ASCII.GetString(result.StandardOutput.Span).Split('\n'))
        {
            if (line.Split(' ') is [var id, _, var size])
            {
                sizes[id] = long.Parse(size, NumberStyles.None, CultureInfo.InvariantCulture);
            }
        }

        // git reads only the start of each, so it does not notice an object that is half written.
        foreach (var id in await session.Objects.FindDamagedAsync(sizes.Keys, cancellationToken))
        {
            sizes.Remove(id);
        }

        return sizes;
    }

    /// <summary>Asks the remotes that promised the objects one after another, like git.</summary>
    private static async Task FetchAsync(WriteSession session, List<string> objectIds, CancellationToken cancellationToken)
    {
        GitCommandFailedException? failure = null;
        foreach (var remote in RepositoryConfig.PromisorRemotes(await session.ReadConfigAsync(cancellationToken)))
        {
            using var input = Lines(objectIds);
            try
            {
                await session.RunAsync(
                    ["fetch", "--quiet", "--no-tags", "--no-recurse-submodules", "--no-write-fetch-head", "--filter=blob:none", "--stdin", remote],
                    WriteInput.None with { StandardInput = input, ConfigOverrides = [NoNegotiation] },
                    cancellationToken);
                return;
            }
            catch (GitCommandFailedException failed)
            {
                failure = failed;
            }
        }

        throw new ContentsNotDownloadedException(objectIds.Count, failure?.StandardError.Trim() ?? string.Empty, failure);
    }

    private static MemoryStream Lines(IReadOnlyList<string> objectIds) => new(Encoding.ASCII.GetBytes(string.Concat(objectIds.Select(id => id + '\n'))));
}

/// <summary>A partial clone does not have files that a write needs, and they cannot be downloaded; nothing was done.</summary>
public sealed class ContentsNotDownloadedException(int count, string output, Exception? inner)
    : Exception($"Nothing was done: this repository is a partial clone, and {(count == 1 ? "a file" : $"{count} files")} needed for it could not be downloaded. Check the connection to the remote, then try again.", inner)
{
    /// <summary>git's explanation (its standard error).</summary>
    public string Output => output;
}

/// <summary>git cannot read contents that a write needs or replaces, because the repository is damaged; nothing was done.</summary>
public sealed class DamagedContentsException(IReadOnlyList<string> paths)
    : Exception($"Nothing was done: the repository is damaged, as after a power failure. git cannot read its copy of {FilesInTheWayException.Name(paths)}, so what the working tree has may be the only good one. Save a copy of it elsewhere, then choose Repair. In a terminal, move the objects that \"git fsck\" calls empty or corrupt out of the repository, and run \"git hash-object -w\" on {(paths.Count == 1 ? "the file" : "the files")} to store {(paths.Count == 1 ? "it" : "them")} again.")
{
    public IReadOnlyList<string> Paths => paths;
}
