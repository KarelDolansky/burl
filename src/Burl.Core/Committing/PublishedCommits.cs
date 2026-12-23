using Burl.Core.Writing;

namespace Burl.Core.Committing;

/// <summary>Tells whether others may already have a commit: a remote-tracking branch contains it.</summary>
internal static class PublishedCommits
{
    /// <param name="session">The write that would take the commit off its branch.</param>
    /// <param name="commit">Full object id.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>Short name of a remote branch that contains the commit; null when none does.</returns>
    public static async Task<string?> RemoteBranchWithAsync(WriteSession session, string commit, CancellationToken cancellationToken)
    {
        var result = await session.ReadAsync(
            ["for-each-ref", "--count=1", "--format=%(refname:lstrip=2)", "--contains", commit, "refs/remotes"],
            cancellationToken);
        var name = System.Text.Encoding.UTF8.GetString(result.StandardOutput.Span).Trim();
        return name.Length == 0 ? null : name;
    }
}

/// <summary>The commit is on a remote branch already; taking it off the local branch makes the two diverge.</summary>
public sealed class CommitPublishedException(string remoteBranch)
    : Exception($"The commit is already on '{remoteBranch}'. Without it the branches diverge, and only a forced push can remove it there.")
{
    public string RemoteBranch => remoteBranch;
}
