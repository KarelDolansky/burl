namespace Burl.Core.Models;

/// <summary>Working-tree status: branch information and changed, untracked and ignored paths.</summary>
public sealed record RepositoryStatus(BranchStatus Branch, IReadOnlyList<StatusEntry> Entries);

/// <summary>The <c># branch.*</c> headers of <c>git status --porcelain=v2 --branch</c>.</summary>
/// <param name="Commit">HEAD commit id; <see langword="null"/> before the first commit.</param>
/// <param name="Head">Current branch name; <see langword="null"/> when HEAD is detached.</param>
/// <param name="Upstream">Configured upstream, also when it no longer exists.</param>
/// <param name="Ahead">Commits ahead of the upstream; <see langword="null"/> without an upstream or when it is gone.</param>
/// <param name="Behind">Commits behind the upstream; like <paramref name="Ahead"/>.</param>
public sealed record BranchStatus(string? Commit, string? Head, string? Upstream, int? Ahead, int? Behind)
{
    public bool IsDetached => Head is null;

    public bool IsUnborn => Commit is null;

    public bool IsUpstreamGone => Upstream is not null && Ahead is null;
}

public enum StatusEntryKind
{
    /// <summary>A tracked path changed in the index and/or the working tree.</summary>
    Changed,

    /// <summary>A rename or copy recorded in the index (<see cref="StatusEntry.OriginalPath"/> is set).</summary>
    RenamedOrCopied,

    /// <summary>A merge conflict (<see cref="StatusEntry.Conflict"/> is set).</summary>
    Unmerged,

    Untracked,

    Ignored,
}

/// <summary>The state of one side (index or working tree) of a tracked path, from the porcelain XY letters.</summary>
public enum FileChange
{
    Unmodified,
    Modified,
    TypeChanged,
    Added,
    Deleted,
    Renamed,
    Copied,
    Unmerged,
}

public enum ConflictKind
{
    BothDeleted,
    AddedByUs,
    DeletedByThem,
    AddedByThem,
    DeletedByUs,
    BothAdded,
    BothModified,
}

/// <summary>
/// State of a submodule entry (porcelain field <c>S&lt;c&gt;&lt;m&gt;&lt;u&gt;</c>). Burl's own status never looks into
/// submodule work trees (<see cref="Git.ReadOnlyCommandPolicy.IgnoreDirtySubmodules"/>), so there the last two are false.
/// </summary>
public sealed record SubmoduleState(bool CommitChanged, bool HasTrackedChanges, bool HasUntrackedFiles);

/// <summary>One record of <c>git status --porcelain=v2 -z</c>.</summary>
/// <param name="Kind">Record type.</param>
/// <param name="Path">Repository-relative path with forward slashes. Collapsed untracked directories end with <c>/</c>.</param>
/// <param name="Index">Change between HEAD and the index (porcelain X).</param>
/// <param name="Worktree">Change between the index and the working tree (porcelain Y).</param>
/// <param name="OriginalPath">Source path of a rename or copy.</param>
/// <param name="Conflict">Merge conflicts: which sides added, modified or deleted the path.</param>
/// <param name="Submodule">Submodules: what changed inside; <see langword="null"/> for other paths.</param>
/// <param name="HeadMode">Octal file mode in HEAD (<c>000000</c> when absent); for conflicts, the mode in the merge base (stage 1).</param>
/// <param name="IndexMode">Octal file mode in the index; for conflicts, stage 2 (ours).</param>
/// <param name="WorktreeMode">Octal file mode in the working tree.</param>
/// <param name="HeadObject">Object id in HEAD; for conflicts, stage 1.</param>
/// <param name="IndexObject">Object id in the index; for conflicts, stage 2 (ours).</param>
/// <param name="TheirsMode">Conflicts only: octal mode of stage 3 (theirs).</param>
/// <param name="TheirsObject">Conflicts only: object id of stage 3 (theirs).</param>
/// <param name="Similarity">Renames and copies: similarity in percent.</param>
public sealed record StatusEntry(
    StatusEntryKind Kind,
    string Path,
    FileChange Index = FileChange.Unmodified,
    FileChange Worktree = FileChange.Unmodified,
    string? OriginalPath = null,
    ConflictKind? Conflict = null,
    SubmoduleState? Submodule = null,
    string? HeadMode = null,
    string? IndexMode = null,
    string? WorktreeMode = null,
    string? HeadObject = null,
    string? IndexObject = null,
    string? TheirsMode = null,
    string? TheirsObject = null,
    int? Similarity = null)
{
    public bool IsDirectory => Path.EndsWith('/');
}
