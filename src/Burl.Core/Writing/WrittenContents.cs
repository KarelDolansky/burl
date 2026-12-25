using System.Text;
using Burl.Core.Git;

namespace Burl.Core.Writing;

/// <summary>
/// Gets ready what a write puts into files, before it changes any of them: git downloads and filters it only after it has
/// deleted files, and stops part way when that fails.
/// </summary>
internal static class WrittenContents
{
    /// <summary>Whether anything can fail then.</summary>
    public static bool NeedPreparation(WriteSession session) => session.Repository.IsPartialClone || session.RequiredFilters.Any;

    /// <summary>Prepares the contents of a commit that the working tree gets as they are, without a merge.</summary>
    /// <exception cref="ContentsNotDownloadedException">Some of them cannot be downloaded.</exception>
    /// <exception cref="FilterFailedException">A filter failed.</exception>
    public static async Task PrepareForCheckoutAsync(WriteSession session, TreeChanges changes, CancellationToken cancellationToken) =>
        await PrepareWrittenAsync(session, await WithoutSparseAsync(session, [changes], merged: null, cancellationToken), cancellationToken);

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
    /// <exception cref="FilterFailedException">A filter failed.</exception>
    public static async Task PrepareForMergeAsync(
        WriteSession session,
        IReadOnlyList<TreeChanges> changes,
        Func<Task<IReadOnlyList<TreeChanges>>>? readOthers,
        CancellationToken cancellationToken)
    {
        if (readOthers is not null && NeedPreparation(session) && session.IsSparse)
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

        await MissingContents.DownloadAsync(session, changes.SelectMany(change => change.OldContents), cancellationToken);
        await PrepareWrittenAsync(session, changes, cancellationToken);
    }

    /// <summary>Prepares the contents that changed files get when they go back to a commit, or to the index.</summary>
    /// <param name="session">The write.</param>
    /// <param name="commit">The commit; null for the index.</param>
    /// <param name="isConcerned">Whether the write sets a file back; null for all of them.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="ContentsNotDownloadedException">Some of them cannot be downloaded.</exception>
    /// <exception cref="FilterFailedException">A filter failed.</exception>
    public static async Task PrepareForChangedAsync(WriteSession session, string? commit, Func<string, bool>? isConcerned, CancellationToken cancellationToken)
    {
        if (NeedPreparation(session))
        {
            var changes = await TreeChanges.FromWorkingTreeAsync(session, commit, cancellationToken);
            await PrepareWrittenAsync(
                session,
                [isConcerned is null ? changes : changes with { Contents = [.. changes.Contents.Where(content => isConcerned(content.Path))] }],
                cancellationToken);
        }
    }

    private static async Task PrepareWrittenAsync(WriteSession session, IReadOnlyList<TreeChanges> changes, CancellationToken cancellationToken)
    {
        await MissingContents.DownloadAsync(session, changes.SelectMany(change => change.Contents), cancellationToken);
        await session.RequiredFilters.EnsureWorkAsync(session, changes, cancellationToken);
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
        if (!NeedPreparation(session) || !session.IsSparse || !session.Repository.Capabilities.SparseCheckoutRules)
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
