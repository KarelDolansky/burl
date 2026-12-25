namespace Burl.Core.Writing;

/// <summary>
/// Gets ready what a write puts into files, before it changes any of them: git downloads and filters it only after it has
/// deleted files, and stops part way when that fails.
/// </summary>
internal static class WrittenContents
{
    /// <summary>Whether anything can fail then.</summary>
    public static bool NeedPreparation(WriteSession session) => session.Repository.IsPartialClone || session.RequiredFilters.Any;

    /// <summary>Prepares the contents that changes write.</summary>
    /// <exception cref="ContentsNotDownloadedException">Some of them cannot be downloaded.</exception>
    /// <exception cref="FilterFailedException">A filter failed.</exception>
    public static async Task PrepareAsync(WriteSession session, IReadOnlyList<TreeChanges> changes, CancellationToken cancellationToken)
    {
        await MissingContents.DownloadAsync(session, changes, cancellationToken);
        await session.RequiredFilters.EnsureWorkAsync(session, changes, cancellationToken);
    }

    /// <summary>Prepares the contents that changed files get when they go back to a commit, or to the index.</summary>
    /// <param name="session">The write.</param>
    /// <param name="commit">The commit; null for the index.</param>
    /// <param name="isConcerned">Chooses the files by their path; null for all.</param>
    /// <param name="cancellationToken">Cancels the preparation.</param>
    /// <exception cref="ContentsNotDownloadedException">Some of them cannot be downloaded.</exception>
    /// <exception cref="FilterFailedException">A filter failed.</exception>
    public static async Task PrepareForChangedAsync(WriteSession session, string? commit, Func<string, bool>? isConcerned, CancellationToken cancellationToken)
    {
        if (NeedPreparation(session))
        {
            var changes = await TreeChanges.FromWorkingTreeAsync(session, commit, cancellationToken);
            await PrepareAsync(
                session,
                [isConcerned is null ? changes : changes with { Contents = [.. changes.Contents.Where(content => isConcerned(content.Path))] }],
                cancellationToken);
        }
    }
}
