using System.Text;
using Burl.Core.Branches;
using Burl.Core.Operations;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Writing;

namespace Burl.Core.Committing;

/// <summary>The commit that was undone.</summary>
/// <param name="Id">Its full object id; the reflog keeps it for a while.</param>
/// <param name="Message">Its whole message, to commit the changes again.</param>
public sealed record UndoneCommit(string Id, string Message);

/// <summary>Takes the last commit off the current branch and keeps its changes staged.</summary>
public static class UndoCommitService
{
    /// <summary>
    /// Moves the branch (or a detached HEAD) to the parent of its last commit with <c>git reset --soft</c>: the index
    /// and the working tree stay as they are.
    /// </summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">A repository with a working tree.</param>
    /// <param name="branch">The branch the user saw as the current one; null when none was checked out.</param>
    /// <param name="commit">Full id of the commit the user asked to undo; it must still be HEAD.</param>
    /// <param name="evenIfPublished">Undo it although a remote branch contains it.</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <exception cref="BranchChangedException">Another branch is checked out now, or none.</exception>
    /// <exception cref="HeadMovedException">HEAD is another commit now.</exception>
    /// <exception cref="CommitNotUndoableException">The commit is the first one or a merge.</exception>
    /// <exception cref="EarlierCommitsMissingException">The commit is the oldest one of a shallow clone.</exception>
    /// <exception cref="CommitPublishedException">A remote branch contains the commit and <paramref name="evenIfPublished"/> is false.</exception>
    /// <exception cref="OperationInProgressException">A merge, rebase or another operation waits for the user.</exception>
    public static Task<UndoneCommit> UndoAsync(
        RepositoryWriter writer,
        RepositoryContext repository,
        string? branch,
        string commit,
        bool evenIfPublished,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentException.ThrowIfNullOrWhiteSpace(commit);
        StagingService.EnsureWorkingTree(repository);
        return writer.RunAsync(
            repository,
            async (session, token) =>
            {
                if (await StatusService.DetectOperationAsync(repository, token) is { } running)
                {
                    throw new OperationInProgressException(running, "commit undo");
                }

                await ExpectedBranch.EnsureAsync(session, branch, token);
                var head = await session.ReadAsync(["log", "-1", "--encoding=UTF-8", "--format=%H%x00%P%x00%B", "HEAD", "--"], token);
                var fields = Encoding.UTF8.GetString(head.StandardOutput.Span).Split('\0', 3);
                if (!string.Equals(fields[0], commit, StringComparison.Ordinal))
                {
                    throw new HeadMovedException();
                }

                var parents = fields[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parents.Length != 1)
                {
                    await EarlierCommits.EnsureAreHereAsync(session, commit, "The commit to go back to is one of them.", token);
                    throw new CommitNotUndoableException(parents.Length == 0
                        ? "This is the first commit of the branch: there is no earlier one to go back to. Amend it instead."
                        : "This is a merge commit: undoing it would leave all changes of the merged branch staged as if they were yours.");
                }

                if (!evenIfPublished)
                {
                    await PublishedCommits.EnsureNoneIsLostAsync(session, parents[0], token);
                }

                await session.RunAsync(["reset", "--quiet", "--soft", parents[0]], token);
                return new UndoneCommit(commit, fields[2].TrimEnd('\n'));
            },
            cancellationToken);
    }
}

/// <summary>The last commit cannot be undone by moving the branch to its parent.</summary>
public sealed class CommitNotUndoableException(string reason) : Exception(reason);
