using System.Text;
using Burl.Core.Git;
using Burl.Core.Repositories;

namespace Burl.Core.Writing;

/// <summary>
/// Downloads the files of commits that a partial clone does not have, before a write needs them. git would do it itself,
/// but only after it has deleted files, so without a connection it stops part way.
/// </summary>
internal static class MissingContents
{
    private const string MissingSuffix = " missing";

    /// <summary>The fetch that git itself starts for missing objects: the remote is told nothing about what is here.</summary>
    private static readonly KeyValuePair<string, string> NoNegotiation = new("fetch.negotiationAlgorithm", "noop");

    /// <summary>Downloads the contents that are not here.</summary>
    /// <exception cref="ContentsNotDownloadedException">Some of them cannot be downloaded.</exception>
    public static async Task DownloadAsync(WriteSession session, IEnumerable<WrittenContent> contents, CancellationToken cancellationToken)
    {
        if (!session.Repository.IsPartialClone)
        {
            return;
        }

        var missing = await FindAsync(session, [.. contents.Select(content => content.ObjectId).Distinct(StringComparer.Ordinal)], cancellationToken);
        if (missing.Count > 0)
        {
            await FetchAsync(session, missing, cancellationToken);
        }
    }

    /// <summary>The objects that are not in the repository, by <c>cat-file --batch-check</c>.</summary>
    public static async Task<IReadOnlyList<string>> FindAsync(WriteSession session, IReadOnlyList<string> objectIds, CancellationToken cancellationToken)
    {
        if (objectIds.Count == 0)
        {
            return [];
        }

        var result = await session.ReadAsync(["cat-file", "--batch-check"], Lines(objectIds), cancellationToken);
        return
        [
            .. Encoding.ASCII.GetString(result.StandardOutput.Span).Split('\n')
                .Where(line => line.EndsWith(MissingSuffix, StringComparison.Ordinal))
                .Select(line => line[..^MissingSuffix.Length]),
        ];
    }

    /// <summary>Asks the remotes that promised the objects one after another, like git.</summary>
    private static async Task FetchAsync(WriteSession session, IReadOnlyList<string> objectIds, CancellationToken cancellationToken)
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
