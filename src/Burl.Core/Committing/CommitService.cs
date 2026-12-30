using System.Text;
using Burl.Core.Branches;
using Burl.Core.Git;
using Burl.Core.Operations;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Writing;

namespace Burl.Core.Committing;

/// <summary>The commit that was made.</summary>
/// <param name="Id">Full object id of the new commit.</param>
/// <param name="Summary">First line of its message.</param>
public sealed record CommitResult(string Id, string Summary);

/// <summary>Commits the index, or replaces the last commit with it.</summary>
public static class CommitService
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Exit code of <c>git commit</c> when it refuses (nothing staged, a hook failed); fatal errors exit with 128.</summary>
    private static readonly IReadOnlySet<int> RefusalExitCodes = new HashSet<int> { 0, 1 };

    /// <summary>
    /// Commits what is staged with the message as written (only surrounding whitespace is removed). The repository's
    /// hooks run (it allows writes, so it is trusted or defines none) with <see cref="GitOptions.HookTimeout"/>.
    /// </summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">A repository with a working tree.</param>
    /// <param name="branch">The branch the user saw as the current one; null when none was checked out.</param>
    /// <param name="seen">The operation in progress the user saw, which the commit may end; null when there was none.</param>
    /// <param name="message">The commit message; it must contain more than whitespace.</param>
    /// <param name="amends">Full id of the commit to replace, which must still be HEAD; null adds a commit.</param>
    /// <param name="hookTimeout">Time limit of the commit including its hooks.</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <exception cref="ArgumentException">The message is empty.</exception>
    /// <exception cref="UnsupportedRepositoryException">The repository is bare.</exception>
    /// <exception cref="IdentityMissingException"><c>user.name</c> or <c>user.email</c> is not set.</exception>
    /// <exception cref="EarlierCommitsMissingException">The commit to replace is the oldest one of a shallow clone.</exception>
    /// <exception cref="CommitRefusedException">git did not commit: nothing staged, a hook failed, the commit could not be signed, the amended commit has no author name.</exception>
    /// <exception cref="BranchChangedException">Another branch is checked out now, or none.</exception>
    /// <exception cref="OperationMovedOnException">An operation has started or ended since, or it is at another commit.</exception>
    /// <exception cref="HeadMovedException">HEAD is not the commit to replace any more.</exception>
    /// <exception cref="ConflictsUnresolvedException">Conflicted files are not resolved and staged yet.</exception>
    /// <exception cref="OperationDamagedException">The commit ends a merge or cherry-pick, and a file with its state is damaged.</exception>
    /// <exception cref="FilesInTheWayException">The commit ends a merge, and the changes that git stashed before it would overwrite files that git does not track.</exception>
    public static Task<CommitResult> CommitAsync(
        RepositoryWriter writer,
        RepositoryContext repository,
        string? branch,
        SeenOperation? seen,
        string message,
        string? amends,
        TimeSpan hookTimeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(message);
        StagingService.EnsureWorkingTree(repository);
        if (string.IsNullOrWhiteSpace(message))
        {
            throw new ArgumentException("The commit message is empty.", nameof(message));
        }

        string[] command = amends is not null
            ? ["commit", "--quiet", "--cleanup=whitespace", "--amend", "--file=-"]
            : ["commit", "--quiet", "--cleanup=whitespace", "--file=-"];

        return writer.RunAsync(
            repository,
            async (session, token) =>
            {
                await ExpectedBranch.EnsureAsync(session, branch, token);
                if (amends is not null)
                {
                    await ExpectedHead.EnsureAsync(session, amends, token);
                    await EarlierCommits.EnsureAreHereAsync(session, amends, EarlierCommits.CutOff, token);
                }

                var running = await StatusService.DetectOperationAsync(repository, token);
                if (running is { } operation)
                {
                    await DamagedOperation.EnsureNoneAsync(repository, operation, OperationStep.Commit, token);
                }

                await SeenOperation.EnsureAsync(repository, seen, running, token);

                if (await OperationDetails.AutoStashAsync(session, OperationInProgress.Merge, token) is { } stash)
                {
                    await FilesInTheWay.EnsureNoneForAutoStashAsync(session, stash, rest: [], token);
                }

                await TreesAhead.WriteStagedAsync(session, token);
                using var input = new MemoryStream(Utf8.GetBytes(message));
                GitResult result;
                try
                {
                    result = await session.RunAsync(command, new WriteInput(input, hookTimeout, RefusalExitCodes), token);
                }
                catch (GitCommandFailedException failed) when (IdentityMissingException.IsIdentityFailure(failed.StandardError))
                {
                    throw new IdentityMissingException(failed);
                }
                catch (GitCommandFailedException failed)
                {
                    if (await ConflictedPath.ReadAllAsync(session, token) is { Count: > 0 } conflicted)
                    {
                        throw new ConflictsUnresolvedException(conflicted.Keys);
                    }

                    throw new CommitRefusedException(failed.StandardError.Trim(), failed);
                }

                if (result.ExitCode != 0)
                {
                    var output = result.StandardError.Trim();
                    throw new CommitRefusedException(output.Length > 0 ? output : Utf8.GetString(result.StandardOutput.Span).Trim());
                }

                var head = await session.ReadAsync(["log", "-1", "--format=%H%x00%s", "HEAD", "--"], token);
                var fields = Utf8.GetString(head.StandardOutput.Span).TrimEnd('\n').Split('\0', 2);
                return new CommitResult(fields[0], fields.Length > 1 ? fields[1] : string.Empty);
            },
            cancellationToken);
    }
}

/// <summary>git did not commit; <see cref="Output"/> says why (git's or a hook's output).</summary>
public sealed class CommitRefusedException(string output, Exception? inner = null) : Exception("git did not commit.", inner)
{
    public string Output => output;
}
