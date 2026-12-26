namespace Burl.Core.Watching;

/// <summary>Maps a file changed inside a git directory to what it means for the views.</summary>
public static class GitDirectoryChanges
{
    private static readonly string[] OperationMarkers = ["MERGE_HEAD", "MERGE_AUTOSTASH", "CHERRY_PICK_HEAD", "REVERT_HEAD", "REBASE_HEAD", "BISECT_LOG"];

    private static readonly string[] OperationDirectories = ["rebase-merge/", "rebase-apply/", "sequencer/"];

    /// <summary>Files of a worktree that say where it is, what it has checked out and whether it is locked.</summary>
    private static readonly string[] WorktreeFiles = ["HEAD", "gitdir", "locked"];

    /// <param name="relativePath">Path relative to the git directory, with <c>/</c> separators.</param>
    /// <param name="sharedOnly">
    /// The path is in the common directory of a linked worktree, whose HEAD, index and operation markers belong to
    /// the main worktree: only refs, config and what the list of worktrees shows count.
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

        if (IsShownInWorktrees(relativePath, sharedOnly))
        {
            return RepositoryChanges.Refs;
        }

        if (sharedOnly)
        {
            return RepositoryChanges.None;
        }

        if (relativePath == "HEAD")
        {
            return RepositoryChanges.Head;
        }

        if (relativePath is "index" or "info/exclude" or "info/attributes"
            || MovesASubmodule(relativePath)
            || OperationMarkers.Contains(relativePath, StringComparer.Ordinal)
            || OperationDirectories.Any(d => relativePath.StartsWith(d, StringComparison.Ordinal) || relativePath == d[..^1]))
        {
            return RepositoryChanges.Status;
        }

        return RepositoryChanges.None;
    }

    /// <summary>
    /// Whether the path is HEAD or a branch of a submodule (<c>modules/&lt;name&gt;/…</c>, where a name may contain
    /// slashes): the commit it has checked out is part of the status.
    /// </summary>
    private static bool MovesASubmodule(string relativePath) =>
        relativePath.StartsWith("modules/", StringComparison.Ordinal)
        && (relativePath.EndsWith("/HEAD", StringComparison.Ordinal)
            || relativePath.EndsWith("/packed-refs", StringComparison.Ordinal)
            || relativePath.Contains("/refs/heads/", StringComparison.Ordinal)
            || relativePath.Contains("/reftable/", StringComparison.Ordinal));

    /// <summary>
    /// Whether the list of worktrees shows the file: of another worktree (<c>worktrees/&lt;name&gt;/…</c>, or the
    /// shared directory for the main one), or the lock of this one.
    /// </summary>
    private static bool IsShownInWorktrees(string relativePath, bool sharedOnly)
    {
        if (!relativePath.StartsWith("worktrees/", StringComparison.Ordinal))
        {
            return relativePath == "locked" || (sharedOnly && relativePath == "HEAD");
        }

        var name = relativePath.IndexOf('/') + 1;
        var end = relativePath.IndexOf('/', name);
        if (end < 0)
        {
            return true;
        }

        var file = relativePath[(end + 1)..];
        return WorktreeFiles.Contains(file, StringComparer.Ordinal) || file.StartsWith("reftable/", StringComparison.Ordinal);
    }
}
