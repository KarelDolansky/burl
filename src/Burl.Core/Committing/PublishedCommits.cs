using System.Text;
using Burl.Core.Refs;
using Burl.Core.Writing;

namespace Burl.Core.Committing;

/// <summary>Tells whether others may already have commits: a remote-tracking branch contains them.</summary>
internal static class PublishedCommits
{
    private const string RemoteBranches = "--remotes";
    private const string RemotePrefix = "refs/remotes/";

    /// <summary>
    /// Makes sure that no published commit is among those the branch loses when it moves from HEAD to
    /// <paramref name="target"/>. A remote branch that git cannot read may contain them, so it counts too.
    /// </summary>
    /// <param name="session">The write that would move the branch.</param>
    /// <param name="target">Full object id of the commit it moves to; null when the branch loses all of its commits.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="CommitPublishedException">A remote branch contains one of them or may contain them.</exception>
    public static async Task EnsureNoneIsLostAsync(WriteSession session, string? target, CancellationToken cancellationToken)
    {
        string[] range = target is null ? ["HEAD"] : ["HEAD", "^" + target];
        var lost = await ListAsync(session, ["rev-list", .. range], cancellationToken);
        if (lost.Count == 0)
        {
            return;
        }

        string[] notOnRemotes = [.. range, "--not", RemoteBranches];
        var skipped = false;
        var unpublished = await UnreadableRefService.SkipUnreadableAsync(
            session.Repository,
            notOnRemotes,
            revisions =>
            {
                skipped = revisions.Count > notOnRemotes.Length;
                return ListAsync(session, ["rev-list", .. revisions], cancellationToken);
            },
            cancellationToken);
        if (lost.Except(unpublished).FirstOrDefault() is { } published)
        {
            var branches = await ListAsync(session, ["for-each-ref", "--count=1", "--format=%(refname:lstrip=2)", "--contains", published, "refs/remotes"], cancellationToken);
            if (branches.Count > 0)
            {
                throw new CommitPublishedException(branches[0], isUnreadable: false);
            }
        }

        if (skipped)
        {
            var refs = await UnreadableRefService.CheckAsync(session.Repository, cancellationToken);
            if (refs.Unreadable.FirstOrDefault(r => r.FullName.StartsWith(RemotePrefix, StringComparison.Ordinal)) is { } unreadable)
            {
                throw new CommitPublishedException(unreadable.FullName[RemotePrefix.Length..], isUnreadable: true);
            }
        }
    }

    private static async Task<IReadOnlyList<string>> ListAsync(WriteSession session, IReadOnlyList<string> command, CancellationToken cancellationToken)
    {
        var result = await session.ReadAsync(command, cancellationToken);
        return Encoding.UTF8.GetString(result.StandardOutput.Span).Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }
}

/// <summary>Commits that would leave the local branch are on a remote branch already, or on one that cannot be read they may be.</summary>
/// <param name="remoteBranch">Short name of the remote branch.</param>
/// <param name="isUnreadable">git cannot read the remote branch.</param>
public sealed class CommitPublishedException(string remoteBranch, bool isUnreadable)
    : Exception(isUnreadable
        ? $"'{remoteBranch}' cannot be read, so it may already have commits that would leave the branch. The two diverge then, and only a forced push can remove the commits there."
        : $"'{remoteBranch}' already has commits that would leave the branch. The two diverge then, and only a forced push can remove the commits there.")
{
    public string RemoteBranch => remoteBranch;

    public bool IsUnreadable => isUnreadable;
}
