using System.Text;
using Burl.Core.Git;

namespace Burl.Core.Writing;

/// <summary>
/// Gets ready what a write puts into files, before it changes any of them: git downloads and filters it only after it has
/// deleted files, and stops part way when that fails, or when the disk is full.
/// </summary>
internal static class WrittenContents
{
    /// <summary>Prepares the contents of a commit that the working tree gets as they are, without a merge.</summary>
    /// <exception cref="ContentsNotDownloadedException">Some of them cannot be downloaded.</exception>
    /// <exception cref="DamagedContentsException">Some of them, or of those that they replace, cannot be read.</exception>
    /// <exception cref="FilterFailedException">A filter failed.</exception>
    /// <exception cref="DiskFullException">They do not fit on the disk.</exception>
    public static async Task PrepareForCheckoutAsync(WriteSession session, TreeChanges changes, CancellationToken cancellationToken) =>
        await PrepareWrittenAsync(session, await WithoutSparseAsync(session, [changes], merged: null, cancellationToken), needsOld: false, cancellationToken);

    /// <summary>
    /// Prepares the contents of changes that are merged with others. git needs the old ones for that too, and for the
    /// summary after a cherry-pick: it ends with an error without them, although the commit is made. A sparse checkout gets
    /// conflicts also outside of its directories.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="changes">The changes.</param>
    /// <param name="readOthers">Reads what the other side changed since the common commit; null when that does not matter, or there is no single one.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="ContentsNotDownloadedException">Some of them cannot be downloaded.</exception>
    /// <exception cref="DamagedContentsException">Some of them, or of those that they replace, cannot be read.</exception>
    /// <exception cref="FilterFailedException">A filter failed.</exception>
    /// <exception cref="DiskFullException">They do not fit on the disk.</exception>
    public static async Task PrepareForMergeAsync(
        WriteSession session,
        IReadOnlyList<TreeChanges> changes,
        Func<Task<IReadOnlyList<TreeChanges>>>? readOthers,
        CancellationToken cancellationToken)
    {
        if (readOthers is not null && session.IsSparse)
        {
            var others = await readOthers();
            var merged = others.SelectMany(change => change.Files).ToHashSet(StringComparer.Ordinal);
            var added = others.SelectMany(change => change.Added).ToHashSet(StringComparer.Ordinal);
            if (others.All(change => change.Deleted.Count == 0)
                && !changes.SelectMany(change => change.Deleted).Any(path => merged.Contains(path) && !added.Contains(path)))
            {
                changes = await WithoutSparseAsync(session, changes, merged, cancellationToken);
            }
        }

        await PrepareWrittenAsync(session, changes, needsOld: true, cancellationToken);
    }

    /// <summary>Prepares the contents that changed files get when they go back to a commit, or to the index.</summary>
    /// <exception cref="ContentsNotDownloadedException">Some of them cannot be downloaded.</exception>
    /// <exception cref="DamagedContentsException">Some of them, or of those that they replace, cannot be read.</exception>
    /// <exception cref="FilterFailedException">A filter failed.</exception>
    /// <exception cref="DiskFullException">They do not fit on the disk.</exception>
    public static Task PrepareForChangedAsync(WriteSession session, TreeChanges changes, CancellationToken cancellationToken) =>
        PrepareWrittenAsync(session, [changes with { OldContents = [] }], needsOld: false, cancellationToken);

    private static async Task PrepareWrittenAsync(WriteSession session, IReadOnlyList<TreeChanges> changes, bool needsOld, CancellationToken cancellationToken)
    {
        var written = changes.SelectMany(change => change.Contents).ToList();
        var old = changes.SelectMany(change => change.OldContents).ToList();
        var sizes = needsOld
            ? await MissingContents.EnsureHereAsync(session, [.. written, .. old], [], cancellationToken)
            : await MissingContents.EnsureHereAsync(session, written, old, cancellationToken);
        var runs = await session.RequiredFilters.PlanAsync(session, changes, cancellationToken);
        session.Space.Add(changes, sizes, runs.Sizes);
        session.Space.EnsureEnough(runs.Downloads);
        await RequiredFilters.EnsureWorkAsync(session, runs, cancellationToken);
    }

    /// <summary>
    /// Leaves out the files that a sparse checkout keeps out of the working tree, unless they are merged. git older than
    /// 2.41 cannot tell them.
    /// </summary>
    private static async Task<IReadOnlyList<TreeChanges>> WithoutSparseAsync(
        WriteSession session,
        IReadOnlyList<TreeChanges> changes,
        HashSet<string>? merged,
        CancellationToken cancellationToken)
    {
        if (!session.IsSparse || !session.Repository.Capabilities.SparseCheckoutRules)
        {
            return changes;
        }

        var paths = changes.SelectMany(change => change.Contents.Concat(change.OldContents)).Select(content => content.Path).ToHashSet(StringComparer.Ordinal);
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(string.Concat(paths.Select(path => path + '\0'))));
        GitResult result;
        try
        {
            result = await session.ReadAsync(["sparse-checkout", "check-rules", "-z"], input, cancellationToken);
        }
        catch (GitCommandFailedException)
        {
            // Without readable rules git has all files in the working tree.
            return changes;
        }

        paths.IntersectWith(Encoding.UTF8.GetString(result.StandardOutput.Span).Split('\0'));
        paths.UnionWith(merged ?? []);
        return
        [
            .. changes.Select(change => change with
            {
                Contents = [.. change.Contents.Where(content => paths.Contains(content.Path))],
                OldContents = [.. change.OldContents.Where(content => paths.Contains(content.Path))],
            }),
        ];
    }
}
