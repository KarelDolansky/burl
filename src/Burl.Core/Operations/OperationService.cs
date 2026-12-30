using System.Collections.Frozen;
using System.Text;
using System.Text.RegularExpressions;
using Burl.Core.Branches;
using Burl.Core.Committing;
using Burl.Core.Content;
using Burl.Core.Git;
using Burl.Core.Models;
using Burl.Core.Parsing;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Storage;
using Burl.Core.Writing;

namespace Burl.Core.Operations;

/// <summary>A merge, rebase, cherry-pick, revert, continue or skip that finished or stopped.</summary>
/// <param name="StoppedIn">The operation that stopped with conflicts, or that git was told not to commit; null when it finished.</param>
public sealed record OperationOutcome(OperationInProgress? StoppedIn);

/// <summary>Which version of a conflicted file to keep.</summary>
public enum ConflictSide
{
    /// <summary>HEAD's version: the current branch in a merge, the commits rebased so far in a rebase.</summary>
    Head,

    /// <summary>The incoming version: the merged commit, or the commit a rebase is applying.</summary>
    Incoming,
}

/// <summary>Starts merges, rebases, cherry-picks and reverts, continues, skips or aborts them, and resolves conflicted files with one side.</summary>
public static partial class OperationService
{
    /// <summary>
    /// Exit codes after which an operation may have stopped. A merge ends with 128 when it cannot write its commit, for
    /// example because signing it failed, and stays in progress; git ends with it also when it refuses to start.
    /// </summary>
    internal static readonly IReadOnlySet<int> StopExitCodes = new HashSet<int> { 0, 1, 2, GaveUp };

    private const string Continue = "--continue";
    private const string Skip = "--skip";
    private const int GaveUp = 128;
    private static readonly IReadOnlySet<int> DifferenceExitCodes = new HashSet<int> { 0, 1 };

    /// <summary>What git says when a revert changes nothing (stable in the C locale); unlike a cherry-pick, it leaves nothing in progress.</summary>
    private static readonly IReadOnlyList<string> NothingToCommit = ["nothing to commit", "nothing added to commit", "no changes added to commit"];

    private static readonly IReadOnlySet<int> CompareExitCodes = new HashSet<int> { 0, 128 };

    /// <summary>Burl's editor for commands that would open one: <c>true</c> exits at once and keeps git's message.</summary>
    internal static readonly IReadOnlyList<KeyValuePair<string, string>> KeepMessage = [new("core.editor", "true")];

    /// <summary>A <c>diff</c> by which Burl decides also has the submodules that the user does not want to see.</summary>
    internal static readonly IReadOnlyList<KeyValuePair<string, string>> ShowSubmodules = [new("diff.ignoreSubmodules", "none")];

    /// <summary>With the user's <c>revert.reference</c> git writes a placeholder as the title and expects an editor to replace it.</summary>
    private static readonly IReadOnlyList<KeyValuePair<string, string>> UsualRevertTitle = [new("revert.reference", "false")];

    /// <summary>Merges a commit into the current branch with git's message, as the user's <c>merge.ff</c> says.</summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">A repository with a working tree.</param>
    /// <param name="branch">The branch the user saw as the current one.</param>
    /// <param name="revision">A commit id or a full ref name.</param>
    /// <param name="timeout">Time limit, the repository's hooks included.</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <exception cref="ArgumentException">The revision is not a commit of the repository.</exception>
    /// <exception cref="BranchChangedException">Another branch is checked out, or none.</exception>
    /// <exception cref="EarlierCommitsMissingException">git needs commits that a shallow clone does not have.</exception>
    /// <exception cref="FilesInTheWayException">git would overwrite files that it does not track.</exception>
    /// <exception cref="MarkedFilesChangedException">git could throw away changes of files it was told to take for unchanged.</exception>
    /// <exception cref="GitRefusedException">git refused, for example because local changes would be overwritten.</exception>
    /// <exception cref="OperationStoppedException">It stopped, but not at a conflict.</exception>
    public static Task<OperationOutcome> MergeAsync(
        RepositoryWriter writer,
        RepositoryContext repository,
        string branch,
        string revision,
        TimeSpan timeout,
        CancellationToken cancellationToken) =>
        StartAsync(writer, repository, branch, revision, "merge", ["merge", "--no-edit", "--no-stat"], timeout, cancellationToken);

    /// <summary>Rebases the current branch onto a commit.</summary>
    /// <inheritdoc cref="MergeAsync"/>
    public static Task<OperationOutcome> RebaseAsync(
        RepositoryWriter writer,
        RepositoryContext repository,
        string branch,
        string revision,
        TimeSpan timeout,
        CancellationToken cancellationToken) =>
        StartAsync(writer, repository, branch, revision, "rebase", ["rebase"], timeout, cancellationToken);

    /// <summary>
    /// Applies one commit on top of the current branch with its message and author. One that stopped with conflicts is
    /// concluded by a commit once they are resolved.
    /// </summary>
    /// <inheritdoc cref="MergeAsync"/>
    /// <exception cref="NothingToApplyException">The current branch has the commit's changes already.</exception>
    /// <exception cref="IdentityMissingException"><c>user.name</c> or <c>user.email</c> is not set.</exception>
    public static Task<OperationOutcome> CherryPickAsync(
        RepositoryWriter writer,
        RepositoryContext repository,
        string branch,
        string revision,
        TimeSpan timeout,
        CancellationToken cancellationToken) =>
        StartAsync(writer, repository, branch, revision, "cherry-pick", ["cherry-pick"], timeout, cancellationToken);

    /// <summary>Adds a commit that takes the changes of an earlier commit back, with git's message.</summary>
    /// <inheritdoc cref="CherryPickAsync"/>
    /// <exception cref="NothingToApplyException">The current branch does not have the commit's changes any more.</exception>
    /// <exception cref="RevertNotCommittedException">git made the changes, but could not commit them.</exception>
    /// <exception cref="IdentityMissingException"><c>user.name</c> or <c>user.email</c> is not set.</exception>
    public static Task<OperationOutcome> RevertAsync(
        RepositoryWriter writer,
        RepositoryContext repository,
        string branch,
        string revision,
        TimeSpan timeout,
        CancellationToken cancellationToken) =>
        StartAsync(writer, repository, branch, revision, "revert", ["revert", "--no-edit"], timeout, cancellationToken);

    /// <summary>
    /// Continues the rebase that stopped, keeping each commit's message, or applies the remaining commits of a cherry-pick or
    /// revert once the one it stopped at is committed.
    /// </summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="temp">Holds the message of a rebased commit, or the steps when they have to change.</param>
    /// <param name="repository">A repository with a working tree.</param>
    /// <param name="seen">The operation the user saw.</param>
    /// <param name="timeout">Time limit, the repository's hooks included.</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <exception cref="FilesInTheWayException">git would overwrite files that it does not track.</exception>
    /// <exception cref="GitRefusedException">git refused, for example because conflicts are not resolved yet.</exception>
    /// <exception cref="ConflictsUnresolvedException">Conflicted files are not resolved and staged yet.</exception>
    /// <exception cref="CommitPendingException">The commit a cherry-pick or revert stopped at is not made yet.</exception>
    /// <exception cref="OperationMovedOnException">It stopped at another commit since, or it is over and another one is in progress.</exception>
    /// <exception cref="NoOperationInProgressException">Nothing that can continue is in progress.</exception>
    /// <exception cref="OperationDamagedException">git would leave out commits or changes, because a file with its state is damaged.</exception>
    /// <exception cref="OperationStoppedException">It stopped again, but not at a conflict.</exception>
    public static Task<OperationOutcome> ContinueAsync(
        RepositoryWriter writer,
        SessionTempDirectory temp,
        RepositoryContext repository,
        SeenOperation seen,
        TimeSpan timeout,
        CancellationToken cancellationToken) =>
        StepAsync(writer, temp, repository, Continue, seen, keepCopies: null, timeout, cancellationToken);

    /// <summary>
    /// Leaves out the commit the rebase, cherry-pick or revert stopped at and continues with the next one. Uncommitted
    /// content that git replaces is copied first and can be restored like a discard.
    /// </summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="temp">Holds the steps of a rebase when they have to change.</param>
    /// <param name="backups">Keeps the copies.</param>
    /// <param name="repository">A repository with a working tree.</param>
    /// <param name="seen">The operation the user saw.</param>
    /// <param name="withoutBackup">Skip without copies (the user agreed after <see cref="DiscardBackupTooLargeException"/>).</param>
    /// <param name="timeout">Time limit, the repository's hooks included.</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <exception cref="DiscardBackupTooLargeException">The files are too large to copy; nothing was skipped.</exception>
    /// <exception cref="DiscardFilesChangedException">Another program wrote files meanwhile; nothing was skipped.</exception>
    /// <inheritdoc cref="ContinueAsync"/>
    public static Task<OperationOutcome> SkipAsync(
        RepositoryWriter writer,
        SessionTempDirectory temp,
        DiscardBackupStore backups,
        RepositoryContext repository,
        SeenOperation seen,
        bool withoutBackup,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(backups);
        return StepAsync(
            writer,
            temp,
            repository,
            Skip,
            seen,
            (session, operation, token) => KeepUncommittedAsync(session, backups, operation, "HEAD", DiscardCause.SkipCommit, withoutBackup, token),
            timeout,
            cancellationToken);
    }

    /// <summary>
    /// Stops the merge, rebase, cherry-pick or revert in progress and puts the branch and working tree back as they were
    /// before it. Uncommitted content that git replaces is copied first and can be restored like a discard.
    /// </summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="backups">Keeps the copies.</param>
    /// <param name="repository">A repository with a working tree.</param>
    /// <param name="seen">The operation the user saw.</param>
    /// <param name="withoutBackup">Abort without copies (the user agreed after <see cref="DiscardBackupTooLargeException"/>).</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <exception cref="NoOperationInProgressException">Nothing that can be aborted is in progress.</exception>
    /// <exception cref="OperationMovedOnException">It is at another commit since, or it is over and another one is in progress.</exception>
    /// <exception cref="OperationDamagedException">git would not bring back changes that it put aside, or cannot abort, because a file with its state is damaged.</exception>
    /// <exception cref="DiscardBackupTooLargeException">The files are too large to copy; nothing was aborted.</exception>
    /// <exception cref="DiscardFilesChangedException">Another program wrote files meanwhile; nothing was aborted.</exception>
    /// <exception cref="FilesInTheWayException">git would overwrite files that it does not track.</exception>
    /// <exception cref="ChangesPutAsideException">The rebase had not started. It is over now, and the changes that git had put aside are in a stash.</exception>
    /// <exception cref="GitRefusedException">git refused.</exception>
    public static Task AbortAsync(
        RepositoryWriter writer,
        DiscardBackupStore backups,
        RepositoryContext repository,
        SeenOperation seen,
        bool withoutBackup,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(backups);
        ArgumentNullException.ThrowIfNull(seen);
        StagingService.EnsureWorkingTree(repository);
        return writer.RunAsync(repository, async (session, token) =>
        {
            if (await StatusService.DetectOperationAsync(repository, cancellationToken) is not { } operation
                || operation is not (OperationInProgress.Merge or OperationInProgress.Rebase or OperationInProgress.CherryPick or OperationInProgress.Revert))
            {
                throw new NoOperationInProgressException();
            }

            await seen.EnsureIsStillAsync(repository, operation, token);
            await DamagedOperation.EnsureNoneAsync(repository, operation, OperationStep.Abort, token);
            if (operation == OperationInProgress.Rebase && await AutoStash.EndUnstartedRebaseAsync(session) is { } aside)
            {
                throw new ChangesPutAsideException(aside.Commit, aside.Place, inner: null);
            }

            var start = await OperationDetails.StartAsync(repository, operation, token) ?? "HEAD";
            var copies = await KeepUncommittedAsync(session, backups, operation, start, DiscardCause.Abort, withoutBackup, token);
            try
            {
                session.Space.EnsureEnough();
                await RefusableAsync(session, [OperationNames.Of(operation), "--abort"], WriteInput.None, token);
            }
            finally
            {
                await copies.CompleteAsync();
            }
        }, cancellationToken);
    }

    /// <summary>Checks the commits that a continue or skip still applies, and the automatic stash after them.</summary>
    /// <exception cref="FilesInTheWayException">git would overwrite files that it does not track.</exception>
    /// <exception cref="LocalChangesInTheWayException">git could overwrite files with local changes.</exception>
    private static async Task EnsureNothingInTheWayOfRestAsync(WriteSession session, OperationInProgress operation, bool skips, CancellationToken cancellationToken)
    {
        var repository = session.Repository;
        IReadOnlyList<MergeStep> steps = [];
        if (operation != OperationInProgress.Rebase)
        {
            var rest = await SequencerTodo.ReadRestAsync(repository.Files, repository.GitDirectory, cancellationToken);
            await FilesInTheWay.EnsureNoneForCommitsAsync(session, rest, reverted: operation == OperationInProgress.Revert, cancellationToken);
            await FilesInTheWay.EnsureNoLocalChangesForRestAsync(session, rest, reverted: operation == OperationInProgress.Revert, skips, cancellationToken);
        }
        else if (await OperationDetails.ReadAsync(repository, cancellationToken) is { Onto: { } onto }
            && await OperationDetails.StartAsync(repository, operation, cancellationToken) is { } tip)
        {
            steps = await FilesInTheWay.EnsureNoneForRestOfRebaseAsync(session, onto, tip, cancellationToken);
        }

        if (await OperationDetails.AutoStashAsync(session, operation, cancellationToken) is { } stash)
        {
            await FilesInTheWay.EnsureNoneForAutoStashAsync(session, stash, steps, cancellationToken);
        }
    }

    /// <summary>Copies the files whose content <c>--abort</c> and <c>--skip</c> may replace and no commit has, also those that git does not track.</summary>
    /// <exception cref="FilesInTheWayException">A directory is in place of a file, or a file in place of a directory.</exception>
    private static async Task<KeptCopies> KeepUncommittedAsync(
        WriteSession session,
        DiscardBackupStore backups,
        OperationInProgress operation,
        string target,
        DiscardCause cause,
        bool withoutBackup,
        CancellationToken cancellationToken)
    {
        await FilesInTheWay.EnsureNoneIsGivenUpAsync(session, staged => StagedAsInCommitAsync(session.Repository, operation, staged, cancellationToken), cancellationToken);
        var untracked = await FilesInTheWay.OfResetAsync(session, target, onlyDifferences: operation != OperationInProgress.Rebase, cancellationToken);
        if (cause == DiscardCause.Abort && await OperationDetails.AutoStashAsync(session, operation, cancellationToken) is { } stash)
        {
            untracked = [.. untracked, .. await FilesInTheWay.OfAutoStashAsync(session, stash, target, cancellationToken)];
        }

        return await KeptCopies.MakeAsync(
            backups,
            session.Repository.WorkingTree!,
            cause,
            withoutBackup ? [] : [.. await UncommittedFilesAsync(session.Repository, operation, cancellationToken), .. untracked],
            withoutBackup,
            cancellationToken);
    }

    /// <summary>
    /// The tracked files with conflicts or changes. One that is staged exactly as in the commit being applied is left out:
    /// that is what git did with most files of the commit, and the commit keeps it.
    /// </summary>
    private static async Task<IReadOnlyList<string>> UncommittedFilesAsync(RepositoryContext repository, OperationInProgress operation, CancellationToken cancellationToken)
    {
        var status = await repository.Runner.RunAsync(repository.Request("status", "--porcelain=v2", "-z", "--untracked-files=no"), cancellationToken);
        var entries = StatusParser.Parse(status.StandardOutput.Span).Entries.Where(entry => entry.Submodule is null).ToList();
        var onlyStaged = entries.Where(entry => entry.Kind != StatusEntryKind.Unmerged && entry.Worktree == FileChange.Unmodified).Select(entry => entry.Path).ToList();
        var inCommit = await StagedAsInCommitAsync(repository, operation, onlyStaged, cancellationToken);
        return [.. entries.Select(entry => entry.Path).Where(path => !inCommit.Contains(path))];
    }

    /// <summary>Finds those of the staged files that are staged exactly as in the commit being applied.</summary>
    private static async Task<IReadOnlySet<string>> StagedAsInCommitAsync(
        RepositoryContext repository,
        OperationInProgress operation,
        IReadOnlyList<string> staged,
        CancellationToken cancellationToken)
    {
        if (staged.Count == 0 || await OperationDetails.StoppedAtAsync(repository, operation, cancellationToken) is not { } commit)
        {
            return FrozenSet<string>.Empty;
        }

        var applied = operation == OperationInProgress.Revert ? commit + "^" : commit;
        var differing = await repository.Runner.RunAsync(
            repository.Request("diff", "--cached", "--name-only", "-z", "--no-renames", applied, "--") with { SuccessExitCodes = CompareExitCodes },
            cancellationToken);
        if (differing.ExitCode != 0)
        {
            // The reverted commit is the first one and has no parent.
            return FrozenSet<string>.Empty;
        }

        return staged.Except(Encoding.UTF8.GetString(differing.StandardOutput.Span).Split('\0', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal)
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// Replaces conflicted files with one side's version, or deletes them when that side has none; they stay conflicted
    /// until staged, so the other version can still be taken. The files are copied first and can be restored like a discard.
    /// </summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="backups">Keeps the copies.</param>
    /// <param name="repository">A repository with a working tree.</param>
    /// <param name="paths">Conflicted paths, relative to the top level.</param>
    /// <param name="side">The version to keep.</param>
    /// <param name="withoutBackup">Replace without copies (the user agreed after <see cref="DiscardBackupTooLargeException"/>).</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <exception cref="ArgumentException">A path is not conflicted, or is a submodule: git does not check out its commit.</exception>
    /// <exception cref="FilesInTheWayException">A folder is in place of a file, or something else in place of its folder.</exception>
    /// <exception cref="DiscardBackupTooLargeException">The files are too large to copy; nothing was replaced.</exception>
    /// <exception cref="DiscardFilesChangedException">Another program wrote files meanwhile; nothing was replaced.</exception>
    /// <exception cref="GitRefusedException">git refused.</exception>
    /// <exception cref="DiscardHookFailedException">The files were replaced, but the repository's hook failed.</exception>
    public static Task<DiscardResult> TakeSideAsync(
        RepositoryWriter writer,
        DiscardBackupStore backups,
        RepositoryContext repository,
        IReadOnlyList<string> paths,
        ConflictSide side,
        bool withoutBackup,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(backups);
        StagingService.EnsureWorkingTree(repository);
        var checkedPaths = StagingService.ValidatePaths(paths);
        return writer.RunAsync(repository, async (session, token) =>
        {
            var conflicted = await ConflictedPath.ReadAllAsync(session, token);
            var notConflicted = checkedPaths.FirstOrDefault(path => !conflicted.ContainsKey(path));
            if (notConflicted is not null)
            {
                throw new ArgumentException($"'{notConflicted}' is not conflicted.", nameof(paths));
            }

            if (checkedPaths.FirstOrDefault(path => conflicted[path].IsSubmodule) is { } submodule)
            {
                throw new ArgumentException($"'{submodule}' is a submodule: check out the commit to keep in it, then mark it as resolved.", nameof(paths));
            }

            await FilesInTheWay.EnsureNoneForSideAsync(session, checkedPaths, token);
            var versions = checkedPaths.Select(path => (Path: path, Version: side == ConflictSide.Head ? conflicted[path].Head : conflicted[path].Incoming)).ToList();
            var kept = versions.Where(file => file.Version is not null).Select(file => file.Path).ToList();
            LongNames.EnsureNone(repository.WorkingTree!, kept);
            await WrittenContents.PrepareForChangedAsync(
                session,
                TreeChanges.Of(versions.Where(file => file.Version is not null).Select(file => (file.Path, file.Version!.Value.Mode, file.Version.Value.ObjectId))),
                token);
            var copies = await KeptCopies.MakeAsync(backups, repository.WorkingTree!, DiscardCause.TakeSide, checkedPaths, withoutBackup, token);
            CheckoutHookFailedException? hookFailure;
            string? backupId;
            try
            {
                session.Space.EnsureEnough();
                hookFailure = kept.Count == 0 ? null : await CheckOutSideAsync(session, kept, side, token);
                foreach (var path in checkedPaths.Except(kept, StringComparer.Ordinal))
                {
                    var location = RepositoryPath.ResolveInWorkingTree(repository.WorkingTree!, path);
                    if (FileType.Of(location) is not (FileKind.Missing or FileKind.Directory))
                    {
                        WorkingTreeFile.Delete(repository.WorkingTree!, location);
                    }
                }
            }
            finally
            {
                backupId = await copies.CompleteAsync();
            }

            var result = new DiscardResult(backupId, checkedPaths, []);
            return hookFailure is null ? result : throw new DiscardHookFailedException(result, hookFailure);
        }, cancellationToken);
    }

    /// <returns>The failure of the post-checkout hook, which runs after all files are written; git ends with its exit code.</returns>
    private static async Task<CheckoutHookFailedException?> CheckOutSideAsync(
        WriteSession session,
        IReadOnlyList<string> paths,
        ConflictSide side,
        CancellationToken cancellationToken)
    {
        var stamps = Stamps(session.Repository, paths);
        try
        {
            await RefusableAsync(
                session,
                ["checkout", side == ConflictSide.Head ? "--ours" : "--theirs", .. WriteCommandPolicy.PathArguments],
                WriteInput.None with { Paths = paths },
                cancellationToken);
            return null;
        }
        catch (GitRefusedException refused) when (!Stamps(session.Repository, paths).Intersect(stamps).Any())
        {
            return new CheckoutHookFailedException(refused.Output, refused);
        }
    }

    private static List<(string Path, FileStamp Stamp)> Stamps(RepositoryContext repository, IReadOnlyList<string> paths) =>
        [.. paths.Select(path => (path, FileStamp.Of(RepositoryPath.ResolveInWorkingTree(repository.WorkingTree!, path))))];

    /// <summary>The conflicted paths whose working-tree file still has conflict markers (lines starting <c>&lt;&lt;&lt;&lt;&lt;&lt;&lt; </c> or <c>&gt;&gt;&gt;&gt;&gt;&gt;&gt; </c>, or longer ones of <c>conflict-marker-size</c>).</summary>
    /// <param name="repository">A repository with a working tree.</param>
    /// <param name="paths">Paths about to be marked as resolved.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    public static async Task<IReadOnlyList<string>> PathsWithConflictMarkersAsync(
        RepositoryContext repository,
        IReadOnlyList<string> paths,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        StagingService.EnsureWorkingTree(repository);
        var checkedPaths = StagingService.ValidatePaths(paths);
        var result = await repository.Runner.RunAsync(repository.Request("ls-files", "--unmerged", "-z"), cancellationToken);
        var conflicted = ConflictedPath.ParseAll(result.StandardOutput.Span);
        var marked = new List<string>();
        foreach (var path in checkedPaths.Where(conflicted.ContainsKey))
        {
            var file = RepositoryPath.ResolveInWorkingTree(repository.WorkingTree!, path);
            if (FileType.Of(file) == FileKind.Regular && await HasConflictMarkersAsync(file, cancellationToken))
            {
                marked.Add(path);
            }
        }

        return marked;
    }

    private static async Task<OperationOutcome> StartAsync(
        RepositoryWriter writer,
        RepositoryContext repository,
        string branch,
        string revision,
        string name,
        IReadOnlyList<string> command,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(branch);
        ArgumentNullException.ThrowIfNull(revision);
        StagingService.EnsureWorkingTree(repository);
        if (!ObjectId().IsMatch(revision) && !FullRef().IsMatch(revision))
        {
            throw new ArgumentException($"'{revision}' is not a commit id or a full ref name.", nameof(revision));
        }

        return await writer.RunAsync(repository, async (session, token) =>
        {
            if (await session.ResolveAsync(revision + "^{commit}", token) is not { } commit)
            {
                throw new ArgumentException($"'{revision}' is not a commit of this repository.", nameof(revision));
            }

            if (await StatusService.DetectOperationAsync(repository, cancellationToken) is { } running)
            {
                throw new OperationInProgressException(running, name);
            }

            await ExpectedBranch.EnsureAsync(session, branch, token);
            if (command[0] is "cherry-pick" or "revert")
            {
                await CommitterIdentity.EnsureKnownAsync(session, token);
            }

            await EnsureEarlierCommitsAreHereAsync(session, command[0], commit, token);
            await EnsureNothingInTheWayAsync(session, command[0], commit, token);
            var hadStagedChanges = command[0] == "revert" && !await IndexIsHeadAsync(session, token);

            var target = FullRef().IsMatch(revision) ? await ShortNameAsync(session, revision, token) : revision;
            try
            {
                var overrides = command[0] switch
                {
                    "rebase" => [RebaseSteps.KeepCommentLines],
                    "revert" => UsualRevertTitle,
                    _ => null,
                };
                return await RunStoppableAsync(session, repository, [.. command, target], new WriteInput(null, timeout, StopExitCodes, ConfigOverrides: overrides), token);
            }
            catch (GitRefusedException refused) when (command[0] == "merge" && EarlierCommitsMissingException.MayExplain(refused.Output))
            {
                throw await EarlierCommits.ExplainUnrelatedAsync(session, refused, token) ?? (Exception)refused;
            }
            catch (GitRefusedException refused) when (command[0] == "revert" && NothingToCommit.Any(text => refused.Output.Contains(text, StringComparison.Ordinal)))
            {
                throw new NothingToApplyException(OperationInProgress.Revert);
            }
            catch (GitRefusedException refused) when (command[0] == "revert" && !hadStagedChanges)
            {
                if (await IndexIsHeadAsync(session, token))
                {
                    throw;
                }

                throw new RevertNotCommittedException(refused.Output, refused);
            }
            catch (OperationStoppedException stopped) when (stopped.Operation == OperationInProgress.CherryPick)
            {
                if (!await IndexIsHeadAsync(session, token))
                {
                    throw;
                }

                await RefusableAsync(session, ["cherry-pick", "--abort"], WriteInput.None, token);
                throw new NothingToApplyException(OperationInProgress.CherryPick);
            }
        }, cancellationToken);
    }

    /// <exception cref="EarlierCommitsMissingException">git does not know what one of the commits changed.</exception>
    private static Task EnsureEarlierCommitsAreHereAsync(WriteSession session, string command, string commit, CancellationToken cancellationToken) => command switch
    {
        "rebase" => EarlierCommits.EnsureAreHereForRebaseAsync(session, commit, cancellationToken),
        "cherry-pick" => EarlierCommits.EnsureAreHereAsync(session, commit, "git would apply all of its files, not only what it changed.", cancellationToken),
        "revert" => EarlierCommits.EnsureAreHereAsync(session, commit, "git would delete all of its files, not only take back what it changed.", cancellationToken),
        _ => Task.CompletedTask,
    };

    /// <exception cref="FilesInTheWayException">git would overwrite files that it does not track.</exception>
    private static async Task EnsureNothingInTheWayAsync(WriteSession session, string command, string commit, CancellationToken cancellationToken)
    {
        switch (command)
        {
            case "merge":
                await FilesInTheWay.EnsureNoneForMergeAsync(
                    session, commit, FastForward.AsConfigured, await AutoStash.IsSetAsync(session, "merge", isPull: false, cancellationToken), cancellationToken);
                break;
            case "rebase":
                await FilesInTheWay.EnsureNoneForRebaseAsync(session, commit, isPull: false, cancellationToken);
                break;
            default:
                await FilesInTheWay.EnsureNoneForCommitsAsync(session, [commit], reverted: command == "revert", cancellationToken);
                await FilesInTheWay.EnsureNoLocalChangesForCommitAsync(session, commit, reverted: command == "revert", cancellationToken);
                break;
        }
    }

    /// <summary>Whether nothing is staged.</summary>
    private static async Task<bool> IndexIsHeadAsync(WriteSession session, CancellationToken cancellationToken) =>
        (await session.ReadAsync(["diff", "--cached", "--quiet"], DifferenceExitCodes, cancellationToken)).ExitCode == 0;

    private static Task<OperationOutcome> StepAsync(
        RepositoryWriter writer,
        SessionTempDirectory temp,
        RepositoryContext repository,
        string step,
        SeenOperation seen,
        Func<WriteSession, OperationInProgress, CancellationToken, Task<KeptCopies>>? keepCopies,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(temp);
        ArgumentNullException.ThrowIfNull(seen);
        StagingService.EnsureWorkingTree(repository);
        return writer.RunAsync(repository, async (session, token) =>
        {
            if (await StatusService.DetectOperationAsync(repository, cancellationToken) is not { } operation
                || operation is not (OperationInProgress.Rebase or OperationInProgress.CherryPick or OperationInProgress.Revert))
            {
                throw new NoOperationInProgressException();
            }

            await seen.EnsureIsStillAsync(repository, operation, token);

            if (step == Continue && await ConflictedPath.ReadAllAsync(session, token) is { Count: > 0 } conflicted)
            {
                throw new ConflictsUnresolvedException(conflicted.Keys);
            }

            // git would make the pending commit with a message without the lines that start with '#'.
            if (step == Continue && operation != OperationInProgress.Rebase && await OperationDetails.IsAtCommitAsync(repository, operation, token))
            {
                throw new CommitPendingException(operation);
            }

            await DamagedOperation.EnsureNoneAsync(repository, operation, OperationStep.Continue, token);
            await EnsureNothingInTheWayOfRestAsync(session, operation, skips: step != Continue, token);
            IReadOnlyList<KeyValuePair<string, string>> overrides = [.. KeepMessage, .. UsualRevertTitle];
            var stoppedAt = await OperationDetails.StoppedAtAsync(repository, operation, token);
            using var scratch = temp.CreateScratch();
            var copies = keepCopies is null ? null : await keepCopies(session, operation, token);
            RebaseSteps.Change? change = null;
            try
            {
                session.Space.EnsureEnough();
                if (operation == OperationInProgress.Rebase)
                {
                    var makesCommit = step == Continue && await HasStagedAsync(session, token);
                    if (!makesCommit)
                    {
                        change = await RebaseSteps.PrepareForNothingLeftAsync(session, scratch, stoppedAt, token);
                    }

                    overrides = await RebaseSteps.KeepMessagesAsync(session, scratch, stoppedAt, makesCommit, token);
                }

                return await RunStoppableAsync(
                    session,
                    repository,
                    [OperationNames.Of(operation), step],
                    new WriteInput(null, timeout, StopExitCodes, ConfigOverrides: overrides),
                    token,
                    skipped: step == Skip ? stoppedAt : null);
            }
            finally
            {
                if (change is not null)
                {
                    await RebaseSteps.TakeBackUnusedAsync(session, scratch, change);
                }

                if (copies is not null)
                {
                    await copies.CompleteAsync();
                }
            }
        }, cancellationToken);
    }

    /// <summary>Whether a continue makes a commit.</summary>
    private static async Task<bool> HasStagedAsync(WriteSession session, CancellationToken cancellationToken) =>
        !(await session.ReadAsync(["diff", "--cached", "--name-only", "-z", "HEAD", "--"], ShowSubmodules, cancellationToken)).StandardOutput.IsEmpty;

    /// <summary>
    /// Runs a command that may stop for the user; an exit code of a stop without an operation in progress is a refusal, and so
    /// is a skip that git gave up while it is still at the commit to skip.
    /// </summary>
    /// <exception cref="OperationStoppedException">It stopped, but not at a conflict.</exception>
    internal static async Task<OperationOutcome> RunStoppableAsync(
        WriteSession session,
        RepositoryContext repository,
        IReadOnlyList<string> command,
        WriteInput input,
        CancellationToken cancellationToken,
        string? skipped = null)
    {
        var result = await RefusableAsync(session, command, input, cancellationToken);
        if (result.ExitCode == 0)
        {
            return new OperationOutcome(await StatusService.DetectOperationAsync(repository, cancellationToken));
        }

        var isStillThere = skipped is not null
            && result.ExitCode == GaveUp
            && await StatusService.DetectOperationAsync(repository, cancellationToken) is { } operation
            && await OperationDetails.StoppedAtAsync(repository, operation, cancellationToken) == skipped;
        return !isStillThere && await StoppedAtConflictAsync(session, repository, result, cancellationToken) is { } stopped
            ? new OperationOutcome(stopped)
            : throw new GitRefusedException(result.Messages(), new GitCommandFailedException(string.Join(' ', command), result.ExitCode, result.StandardError));
    }

    /// <summary>The operation that a failed command left in progress because of conflicts; null when it left none in progress.</summary>
    /// <exception cref="OperationStoppedException">One is in progress, but there is no conflict.</exception>
    internal static async Task<OperationInProgress?> StoppedAtConflictAsync(
        WriteSession session,
        RepositoryContext repository,
        GitResult result,
        CancellationToken cancellationToken)
    {
        if (await StatusService.DetectOperationAsync(repository, cancellationToken) is not { } operation)
        {
            return null;
        }

        return await ConflictedPath.ReadAllAsync(session, cancellationToken) is { Count: > 0 }
            ? operation
            : throw new OperationStoppedException(operation, result.Messages());
    }

    private static async Task<GitResult> RefusableAsync(WriteSession session, IReadOnlyList<string> command, WriteInput input, CancellationToken cancellationToken)
    {
        try
        {
            return await session.RunAsync(command, input, cancellationToken);
        }
        catch (GitCommandFailedException failed)
        {
            throw new GitRefusedException(failed.StandardError.Trim(), failed);
        }
    }

    /// <summary>The shortest unambiguous name of a ref, which git's merge message names (<c>Merge branch 'topic'</c>).</summary>
    private static async Task<string> ShortNameAsync(WriteSession session, string fullRef, CancellationToken cancellationToken)
    {
        var result = await session.ReadAsync(["for-each-ref", "--format=%(refname:short)", fullRef], cancellationToken);
        var name = Encoding.UTF8.GetString(result.StandardOutput.Span).Trim();
        return name.Length == 0 || name.Contains('\n', StringComparison.Ordinal) || name.StartsWith('-') ? fullRef : name;
    }

    private static async Task<bool> HasConflictMarkersAsync(string file, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(file, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (ConflictMarker().IsMatch(line))
            {
                return true;
            }
        }

        return false;
    }

    [GeneratedRegex("^[0-9a-f]{4,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex ObjectId();

    [GeneratedRegex("^(<{7,}|>{7,}) ", RegexOptions.CultureInvariant)]
    private static partial Regex ConflictMarker();

    [GeneratedRegex("^refs/(heads|remotes|tags)/[^-]", RegexOptions.CultureInvariant)]
    private static partial Regex FullRef();
}

/// <summary>An operation cannot start while another operation waits for the user.</summary>
public sealed class OperationInProgressException(OperationInProgress running, string requested)
    : Exception($"Finish or abort the {OperationNames.Of(running)} in progress before starting a {requested}.")
{
    public OperationInProgress Running => running;
}

/// <summary>
/// An operation stopped for something other than a conflict, such as a hook that failed or an untracked file in the way.
/// It is still in progress; <see cref="Output"/> says why (git's or a hook's output).
/// </summary>
public sealed class OperationStoppedException(OperationInProgress operation, string output)
    : Exception($"The {OperationNames.Of(operation)} stopped, but not at a conflict. Solve what git says, then finish or abort it.")
{
    public OperationInProgress Operation => operation;

    public string Output => output;
}

/// <summary>
/// git staged the changes of a revert, but could not commit them, for example because signing the commit failed. Unlike
/// after a cherry-pick, no operation is in progress then; <see cref="Output"/> says why.
/// </summary>
public sealed class RevertNotCommittedException(string output, Exception inner)
    : Exception("The changes of the revert are staged, but git could not commit them. Solve what git says, then commit or discard them.", inner)
{
    public string Output => output;
}

/// <summary>Conflicted files must be resolved and staged before the operation can continue.</summary>
public sealed class ConflictsUnresolvedException(IEnumerable<string> paths)
    : Exception("Resolve the conflicts and stage the files first.")
{
    public IReadOnlyList<string> Paths { get; } = [.. paths.Order(StringComparer.Ordinal)];
}

/// <summary>The cherry-pick or revert would make an empty commit; it was taken back.</summary>
public sealed class NothingToApplyException(OperationInProgress operation)
    : Exception(operation == OperationInProgress.Revert
        ? "There is nothing to revert: the current branch does not have the changes of this commit any more."
        : "There is nothing to cherry-pick: the current branch has the changes of this commit already.");

/// <summary>The commit a cherry-pick or revert of several commits stopped at must be made before the others are applied.</summary>
public sealed class CommitPendingException(OperationInProgress operation)
    : Exception($"Commit the {OperationNames.Of(operation)} before you continue it, or skip the commit.");

/// <summary>Nothing that Burl can continue or abort is in progress (for continue and skip: a merge).</summary>
public sealed class NoOperationInProgressException()
    : Exception("No such operation is in progress.");

/// <summary>The names of operations as messages use them.</summary>
internal static class OperationNames
{
    public static string Of(OperationInProgress operation) => operation switch
    {
        OperationInProgress.CherryPick => "cherry-pick",
        OperationInProgress.ApplyMailbox => "patch series",
        _ => operation.ToString().ToLowerInvariant(),
    };
}
