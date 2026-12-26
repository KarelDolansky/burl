using Burl.Core.Models;

namespace Burl.Core.Repositories;

/// <summary>An operation git has stopped in the middle of, waiting for the user.</summary>
public enum OperationInProgress
{
    Merge,
    Rebase,
    ApplyMailbox,
    CherryPick,
    Revert,
    Bisect,
}

/// <summary>Numbers of changed paths, as the status list groups them.</summary>
public sealed record ChangeCounts(int Staged, int Unstaged, int Untracked, int Conflicted);

/// <summary>
/// HEAD, branch, upstream, operation in progress and changes of a repository. A bare repository has no changes.
/// </summary>
/// <param name="Branch">HEAD, its branch and the upstream.</param>
/// <param name="Operation">The operation in progress, or null.</param>
/// <param name="LeftStash">
/// The commit with changes that git put aside for a merge (<c>merge.autoStash</c>) and did not bring back, because it was
/// stopped or the merge was a squash. They are not in the list of stashes. Null for none, and while the merge is in progress.
/// </param>
/// <param name="Changes">Numbers of the changes.</param>
/// <param name="Entries">The changed paths.</param>
public sealed record RepositoryStatus(
    BranchStatus Branch,
    OperationInProgress? Operation,
    string? LeftStash,
    ChangeCounts Changes,
    IReadOnlyList<StatusEntry> Entries);
