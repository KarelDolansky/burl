using System.Text;
using Burl.Core.Refs;
using Burl.Core.Writing;

namespace Burl.Core.Committing;

/// <summary>Tells whether others may already have commits: a remote-tracking branch contains them.</summary>
internal static class PublishedCommits
{
    /// <summary>Looks for published commits among those the branch loses when it moves from HEAD to <paramref name="target"/>.</summary>
    /// <param name="session">The write that would move the branch.</param>
    /// <param name="target">Full object id of the commit it moves to; null when the branch loses all of its commits.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>Short name of a remote branch that contains one of them; null when none does.</returns>
    public static async Task<string?> RemoteBranchWithLostCommitAsync(WriteSession session, string? target, CancellationToken cancellationToken)
    {
        string[] range = target is null ? ["HEAD"] : ["HEAD", "^" + target];
        var lost = await ListAsync(session, ["rev-list", .. range], cancellationToken);
        if (lost.Count == 0)
        {
            return null;
        }

        var unpublished = await UnreadableRefService.SkipUnreadableAsync(
            session.Repository,
            [.. range, "--not", "--remotes"],
            revisions => ListAsync(session, ["rev-list", .. revisions], cancellationToken),
            cancellationToken);
        if (lost.Except(unpublished).FirstOrDefault() is not { } published)
        {
            return null;
        }

        var branches = await ListAsync(session, ["for-each-ref", "--count=1", "--format=%(refname:lstrip=2)", "--contains", published, "refs/remotes"], cancellationToken);
        return branches.Count > 0 ? branches[0] : null;
    }

    private static async Task<IReadOnlyList<string>> ListAsync(WriteSession session, IReadOnlyList<string> command, CancellationToken cancellationToken)
    {
        var result = await session.ReadAsync(command, cancellationToken);
        return Encoding.UTF8.GetString(result.StandardOutput.Span).Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }
}

/// <summary>Commits that would leave the local branch are on a remote branch already.</summary>
public sealed class CommitPublishedException(string remoteBranch)
    : Exception($"'{remoteBranch}' already has commits that would leave the branch. The two diverge then, and only a forced push can remove the commits there.")
{
    public string RemoteBranch => remoteBranch;
}
