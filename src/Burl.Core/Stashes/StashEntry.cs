using Burl.Core.History;

namespace Burl.Core.Stashes;

/// <summary>One stash, newest first in <c>git stash list</c>.</summary>
/// <param name="Name">The reflog selector, <c>stash@{0}</c> for the newest; <c>not listed</c> without one.</param>
/// <param name="Message">The stash message (<c>WIP on main: …</c> or <c>On main: &lt;message&gt;</c>).</param>
/// <param name="Commit">
/// The stash commit. Its tree is the stashed working tree; its parents are the commit it was made on, the stashed
/// index and, when untracked files were stashed, a parentless commit of those files.
/// </param>
/// <param name="UntrackedCommit">Full id of the commit of the stashed untracked files; <see langword="null"/> for none.</param>
/// <param name="IsListed">
/// Whether git has it in the list. After a power failure one can be missing there, although nothing of it is lost: git
/// applies and deletes only those in the list, so it has to be added again first.
/// </param>
public sealed record StashEntry(string Name, string Message, CommitSummary Commit, string? UntrackedCommit, bool IsListed)
{
    /// <summary>Full id of the commit the stash was made on.</summary>
    public string BaseCommit => Commit.Parents[0];
}
