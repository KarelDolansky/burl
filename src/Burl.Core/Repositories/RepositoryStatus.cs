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
public sealed record RepositoryStatus(
    BranchStatus Branch,
    OperationInProgress? Operation,
    ChangeCounts Changes,
    IReadOnlyList<StatusEntry> Entries);
