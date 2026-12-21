namespace Burl.Core.Worktrees;

/// <summary>A working tree of the repository, from <c>git worktree list --porcelain</c>.</summary>
/// <param name="Path">Absolute path of the working tree (of the repository directory for a bare main worktree).</param>
/// <param name="Head">Full id of the checked-out commit; <see langword="null"/> for a bare repository or an unborn branch.</param>
/// <param name="Branch">Full name of the checked-out branch (<c>refs/heads/main</c>); <see langword="null"/> when detached or bare.</param>
/// <param name="IsMain">The main working tree (or the bare repository), listed first by git.</param>
/// <param name="IsBare">The bare repository itself, which has no working tree.</param>
/// <param name="IsDetached">HEAD is detached.</param>
/// <param name="IsLocked">Locked against pruning (for example on removable media).</param>
/// <param name="LockReason">The reason given when it was locked; <see langword="null"/> for none.</param>
/// <param name="IsPrunable">Its directory is gone, so <c>git worktree prune</c> would remove it.</param>
/// <param name="IsCurrent">The working tree Burl has open.</param>
public sealed record Worktree(
    string Path,
    string? Head,
    string? Branch,
    bool IsMain,
    bool IsBare,
    bool IsDetached,
    bool IsLocked,
    string? LockReason,
    bool IsPrunable,
    bool IsCurrent);
