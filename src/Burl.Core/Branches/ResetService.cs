using System.Text;
using System.Text.RegularExpressions;
using Burl.Core.Committing;
using Burl.Core.Git;
using Burl.Core.Operations;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Writing;

namespace Burl.Core.Branches;

/// <summary>What happens to the changes of the commits a reset takes off the branch.</summary>
public enum ResetMode
{
    /// <summary>They stay in the working tree and are staged.</summary>
    KeepStaged,

    /// <summary>They stay in the working tree, not staged; what was staged is not any more.</summary>
    KeepUnstaged,

    /// <summary>They go away. Local changes that are not committed stay; git refuses when they touch the same files.</summary>
    Drop,
}

/// <summary>Moves the current branch to another commit.</summary>
public static partial class ResetService
{
    private static readonly IReadOnlySet<int> VerifyExitCodes = new HashSet<int> { 0, 1, 128 };

    /// <summary>Exit code 1: some files have changes, which stay as they are.</summary>
    private static readonly IReadOnlySet<int> RefreshExitCodes = new HashSet<int> { 0, 1 };

    /// <summary>Moves the current branch (or a detached HEAD) to <paramref name="target"/>. Its old commits stay in the reflog for a while.</summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">A repository with a working tree.</param>
    /// <param name="head">Full id of the commit the user saw as HEAD; it must still be.</param>
    /// <param name="target">Object id of the commit to move to.</param>
    /// <param name="mode">What happens to the changes of the commits that leave the branch.</param>
    /// <param name="evenIfPublished">Move it although a remote branch contains commits that leave it.</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <exception cref="ArgumentException">The target is not a commit of the repository.</exception>
    /// <exception cref="HeadMovedException">HEAD is another commit now.</exception>
    /// <exception cref="CommitPublishedException">A remote branch contains commits that leave the branch and <paramref name="evenIfPublished"/> is false.</exception>
    /// <exception cref="OperationInProgressException">A merge, rebase or another operation waits for the user.</exception>
    /// <exception cref="GitRefusedException">git refused because local changes would be lost.</exception>
    public static Task ResetAsync(
        RepositoryWriter writer,
        RepositoryContext repository,
        string head,
        string target,
        ResetMode mode,
        bool evenIfPublished,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(target);
        StagingService.EnsureWorkingTree(repository);
        if (!ObjectId().IsMatch(target))
        {
            throw new ArgumentException($"'{target}' is not a commit id.", nameof(target));
        }

        var option = mode switch
        {
            ResetMode.KeepStaged => "--soft",
            ResetMode.KeepUnstaged => "--mixed",
            ResetMode.Drop => "--keep",
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null),
        };
        return writer.RunAsync(
            repository,
            async (session, token) =>
            {
                if (await StatusService.DetectOperationAsync(repository, token) is { } running)
                {
                    throw new OperationInProgressException(running, "reset");
                }

                if (await ResolveAsync(session, "HEAD", token) != head)
                {
                    throw new HeadMovedException();
                }

                var commit = await ResolveAsync(session, target, token)
                    ?? throw new ArgumentException($"'{target}' is not a commit of this repository.", nameof(target));
                if (!evenIfPublished && await PublishedCommits.RemoteBranchWithLostCommitAsync(session, commit, token) is { } remoteBranch)
                {
                    throw new CommitPublishedException(remoteBranch);
                }

                if (mode == ResetMode.Drop)
                {
                    await session.RunAsync(["update-index", "-q", "--refresh"], WriteInput.None with { SuccessExitCodes = RefreshExitCodes }, token);
                }

                try
                {
                    await session.RunAsync(["reset", "--quiet", option, commit], token);
                }
                catch (GitCommandFailedException failed)
                {
                    throw new GitRefusedException(failed.StandardError.Trim(), failed);
                }
            },
            cancellationToken);
    }

    private static async Task<string?> ResolveAsync(WriteSession session, string revision, CancellationToken cancellationToken)
    {
        var result = await session.ReadAsync(["rev-parse", "--verify", "--quiet", revision + "^{commit}"], VerifyExitCodes, cancellationToken);
        return result.ExitCode == 0 ? Encoding.ASCII.GetString(result.StandardOutput.Span).Trim() : null;
    }

    [GeneratedRegex("^[0-9a-f]{4,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex ObjectId();
}
