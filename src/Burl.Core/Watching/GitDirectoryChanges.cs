namespace Burl.Core.Watching;

/// <summary>Maps a file changed inside a git directory to what it means for the views.</summary>
public static class GitDirectoryChanges
{
    private static readonly string[] OperationMarkers = ["MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD", "REBASE_HEAD"];

    private static readonly string[] OperationDirectories = ["rebase-merge/", "rebase-apply/", "sequencer/"];

    /// <param name="relativePath">Path relative to the git directory, with <c>/</c> separators.</param>
    /// <param name="sharedOnly">
    /// The path is in the common directory of a linked worktree, whose HEAD, index and operation markers belong to
    /// the main worktree: only refs and config count.
    /// </param>
    public static RepositoryChanges Classify(string relativePath, bool sharedOnly)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        if (relativePath.EndsWith(".lock", StringComparison.Ordinal))
        {
            return RepositoryChanges.None;
        }

        if (relativePath == "packed-refs" || relativePath.StartsWith("refs/", StringComparison.Ordinal))
        {
            return RepositoryChanges.Refs;
        }

        if (relativePath.StartsWith("reftable/", StringComparison.Ordinal))
        {
            // One set of tables holds the refs and HEAD.
            return sharedOnly ? RepositoryChanges.Refs : RepositoryChanges.Refs | RepositoryChanges.Head;
        }

        if (relativePath == "config")
        {
            return RepositoryChanges.Refs | RepositoryChanges.Status;
        }

        if (sharedOnly)
        {
            return RepositoryChanges.None;
        }

        if (relativePath == "HEAD")
        {
            return RepositoryChanges.Head;
        }

        if (relativePath is "index" or "info/exclude"
            || OperationMarkers.Contains(relativePath, StringComparer.Ordinal)
            || OperationDirectories.Any(d => relativePath.StartsWith(d, StringComparison.Ordinal) || relativePath == d[..^1]))
        {
            return RepositoryChanges.Status;
        }

        return RepositoryChanges.None;
    }
}
