namespace Burl.Core.Git;

/// <summary>
/// Faster or safer code paths available in the installed git. Every feature has an equally correct path for older
/// versions, so a capability only changes speed or the way a limitation is reported.
/// </summary>
public sealed record GitCapabilities(GitVersion Version)
{
    /// <summary><c>for-each-ref --format=%(ahead-behind:&lt;ref&gt;)</c>: ahead/behind of all branches in one call (2.41).</summary>
    public bool AheadBehindFormat => Version >= new GitVersion(2, 41, 0);

    /// <summary><c>fetch --all --no-write-fetch-head</c> leaves <c>FETCH_HEAD</c> alone; older git drops the option for each remote (2.41).</summary>
    public bool FetchAllKeepsFetchHead => Version >= new GitVersion(2, 41, 0);

    /// <summary><c>worktree list --porcelain -z</c>: paths and lock reasons may contain line breaks (2.36).</summary>
    public bool WorktreeListNul => Version >= new GitVersion(2, 36, 0);

    /// <summary><c>ls-files --sparse</c>: a sparse index is listed as it is; otherwise git writes directory objects to list all files (2.36).</summary>
    public bool ListsSparseIndex => Version >= new GitVersion(2, 36, 0);

    /// <summary><c>core.fsync</c>: refs and the index reach the disk before a write ends, not only objects (2.36).</summary>
    public bool Fsync => Version >= new GitVersion(2, 36, 0);

    /// <summary>A <c>merge</c> that git gives up resets the files and applies the local changes again; older git leaves both alone (2.38).</summary>
    public bool MergeRollsBack => Version >= new GitVersion(2, 38, 0);

    /// <summary><c>sparse-checkout check-rules</c>: which files a sparse checkout has in the working tree (2.41).</summary>
    public bool SparseCheckoutRules => Version >= new GitVersion(2, 41, 0);

    /// <summary><c>merge</c>, <c>cherry-pick</c> and <c>revert</c> never replace a file with local changes; the strategy of older git can, when a folder was renamed (2.34).</summary>
    public bool MergeKeepsLocalChanges => Version >= new GitVersion(2, 34, 0);

    /// <summary><c>stash apply</c> never replaces a file with local changes; it merged like older git longer than the other commands (2.37).</summary>
    public bool StashKeepsLocalChanges => Version >= new GitVersion(2, 37, 0);

    /// <summary><c>stash apply</c> writes the untracked files last, by the <c>.gitattributes</c> of the stash; older git may write them first, by those from before (2.34).</summary>
    public bool StashWritesUntrackedLast => Version >= new GitVersion(2, 34, 0);

    /// <summary><c>stash apply --index</c> merges the staged changes; older git takes everything out of the index first, and then refuses if there was anything (2.98).</summary>
    public bool StashMergesIndex => Version >= new GitVersion(2, 98, 0);

    /// <summary>
    /// <c>push --force-if-includes</c> works when the remote-tracking branch has no reflog, as right after a clone. Older git
    /// then compares with a time that it never read, and may refuse a branch that has had the commits of the remote (2.98).
    /// </summary>
    public bool ForceIfIncludesWithoutReflog => Version >= new GitVersion(2, 98, 0);

    /// <summary><c>attr.tree</c>: <c>check-attr</c> can answer by the <c>.gitattributes</c> of a commit; older git ignores it and answers by those of the working tree (2.43).</summary>
    public bool ReadsAttributesOfCommits => Version >= new GitVersion(2, 43, 0);

    /// <summary><c>GIT_NO_LAZY_FETCH</c> is honoured: reading a missing object of a partial clone fails instead of fetching (2.44).</summary>
    public bool NoLazyFetch => Version >= new GitVersion(2, 44, 0);
}
