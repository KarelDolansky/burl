using System.Text;
using Burl.Core.Content;
using Burl.Core.Files;
using Burl.Core.Git;
using Burl.Core.Operations;
using Burl.Core.Parsing;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Writing;

namespace Burl.Core.Stashes;

/// <summary>An applied or popped stash.</summary>
/// <param name="Conflicts">The stash conflicted with the working tree; conflicted files are left to resolve, and a popped stash is kept.</param>
public sealed record StashApplyResult(bool Conflicts);

/// <summary>Saves local changes as a stash, applies or pops a stash, and drops one.</summary>
public static class StashWriteService
{
    /// <summary>What git says of an untracked file of a stash that exists, after its path (stable in the C locale).</summary>
    private const string AlreadyExists = " already exists, no checkout";

    /// <summary>git's last line after that.</summary>
    private const string UntrackedNotRestored = "error: could not restore untracked files from stash";

    /// <summary>What git before 2.31 says of a new file in place of a directory when it has applied the stash and unstages it (stable in the C locale).</summary>
    private const string NotUnstaged = " appears as both a file and as a directory";

    private const int ConflictExitCode = 1;
    private static readonly IReadOnlySet<int> RefusableExitCodes = new HashSet<int> { 0, ConflictExitCode };

    /// <summary>Takes the place of the user's setting, with which git restores the index without <c>--index</c> too.</summary>
    private static readonly KeyValuePair<string, string> WithoutIndex = new("stash.index", "false");

    /// <summary>Saves the staged and unstaged changes (and untracked files when asked) and cleans the working tree.</summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">A repository with a working tree.</param>
    /// <param name="message">The stash message; null or blank for git's own (<c>WIP on &lt;branch&gt;: …</c>).</param>
    /// <param name="includeUntracked">Also stash untracked files (ignored files stay).</param>
    /// <param name="evenIfFiltered">Stash also files that come back without what a filter leaves out.</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <returns>False when there was nothing to stash.</returns>
    /// <exception cref="OperationNotStashableException">A merge, cherry-pick or revert waits for its commit.</exception>
    /// <exception cref="RenamedInCaseException">git could not bring a file back whose new name the disk takes for the old one; nothing was stashed.</exception>
    /// <exception cref="FilesInTheWayException">Files that git does not track are in place of tracked ones, and the stash would not have them.</exception>
    /// <exception cref="MarkedFilesChangedException">git would throw away changes of files it was told to take for unchanged.</exception>
    /// <exception cref="FilesHeldException">git could not remove or replace a changed file; nothing was stashed.</exception>
    /// <exception cref="BinaryAsTextException">git would damage a binary file, because <c>.gitattributes</c> calls it text; nothing was stashed.</exception>
    /// <exception cref="AlwaysChangedException">git could not bring the stash back, because it always takes one of the files for changed; nothing was stashed.</exception>
    /// <exception cref="FilteredAwayException">A filter leaves out a part of a file, and <paramref name="evenIfFiltered"/> is false; nothing was stashed.</exception>
    /// <exception cref="StashIncompleteException">The stash was made, but the working tree was not cleaned.</exception>
    /// <exception cref="GitRefusedException">git refused, for example before the first commit.</exception>
    public static Task<bool> PushAsync(
        RepositoryWriter writer,
        RepositoryContext repository,
        string? message,
        bool includeUntracked,
        bool evenIfFiltered,
        CancellationToken cancellationToken) =>
        PushAsync(writer, repository, message, includeUntracked, paths: null, evenIfFiltered, cancellationToken);

    /// <summary>
    /// Saves the staged, unstaged and untracked changes of the paths and cleans only those. git copies what is staged
    /// in other files into the stash as well; it stays staged.
    /// </summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">A repository with a working tree.</param>
    /// <param name="message">The stash message; null or blank for git's own.</param>
    /// <param name="paths">Repository-relative files or directories (a trailing <c>/</c> names a directory).</param>
    /// <param name="evenIfFiltered">Stash also files that come back without what a filter leaves out.</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <returns>False when there was nothing to stash.</returns>
    /// <exception cref="InvalidRepositoryPathException">A path is not allowed.</exception>
    /// <exception cref="PathNotStashableException">A path has a staged deletion, does not exist any more, or git would bring it back otherwise.</exception>
    /// <exception cref="RenamedInCaseException">git could not bring a file back whose new name the disk takes for the old one; nothing was stashed.</exception>
    /// <exception cref="FilesInTheWayException">Files that git does not track are in place of tracked ones, and the stash could not be applied.</exception>
    /// <exception cref="FilesHeldException">git could not remove or replace one of the files; nothing was stashed.</exception>
    /// <exception cref="BinaryAsTextException">git would damage a binary file, because <c>.gitattributes</c> calls it text; nothing was stashed.</exception>
    /// <exception cref="AlwaysChangedException">git could not bring the stash back, because it always takes one of the files for changed; nothing was stashed.</exception>
    /// <exception cref="FilteredAwayException">A filter leaves out a part of a file, and <paramref name="evenIfFiltered"/> is false; nothing was stashed.</exception>
    /// <exception cref="StashIncompleteException">The stash was made, but the working tree was not cleaned.</exception>
    /// <exception cref="GitRefusedException">git refused.</exception>
    public static Task<bool> PushPathsAsync(
        RepositoryWriter writer,
        RepositoryContext repository,
        string? message,
        IReadOnlyList<string> paths,
        bool evenIfFiltered,
        CancellationToken cancellationToken) =>
        PushAsync(writer, repository, message, includeUntracked: true, StagingService.ValidatePaths(paths), evenIfFiltered, cancellationToken);

    private static Task<bool> PushAsync(
        RepositoryWriter writer,
        RepositoryContext repository,
        string? message,
        bool includeUntracked,
        IReadOnlyList<string>? paths,
        bool evenIfFiltered,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        StagingService.EnsureWorkingTree(repository);
        var text = string.IsNullOrWhiteSpace(message) ? null : message.Trim();
        return writer.RunAsync(repository, async (session, token) =>
        {
            if (paths is not null)
            {
                await EnsureStashableAsync(session, repository.WorkingTree!, paths, token);
            }
            else if (await OperationDetails.ReadAsync(repository, token) is { Operation: { } running } details
                && (details.Incoming is not null || running == OperationInProgress.Merge))
            {
                throw new OperationNotStashableException(running);
            }

            await FilesInTheWay.EnsureNoneForNewStashAsync(session, paths, includeUntracked, token);
            var (files, leavesOut) = await EnsureNotHeldAsync(session, repository.WorkingTree!, paths, includeUntracked, evenIfFiltered, token);
            await UnlistedStashes.AddAllToListAsync(session, token);
            var before = await StashTipAsync(session, token);

            // With --quiet git keeps to itself why it could not stash.
            List<string> command = ["stash", "push"];
            if (includeUntracked)
            {
                command.Add("--include-untracked");
            }

            if (text is not null)
            {
                command.AddRange(["--message", text]);
            }

            await StashedContents.WriteAheadAsync(session, repository.WorkingTree!, files, areAll: paths is null, token);
            try
            {
                await (paths is null ? session.RunAsync(command, token) : session.RunOnPathsAsync(command, leavesOut ? files : paths, token));
            }
            catch (GitCommandFailedException failed)
            {
                if (await StashTipAsync(session, token) != before)
                {
                    throw new StashIncompleteException(failed);
                }

                throw;
            }
            catch (RepositoryLockedException locked)
            {
                if (await StashTipAsync(session, token) != before)
                {
                    throw new StashIncompleteException(locked);
                }

                throw;
            }

            return await StashTipAsync(session, token) != before;
        }, cancellationToken);
    }

    /// <summary>Applies a stash to the working tree, and drops it afterwards when <paramref name="pop"/> is set.</summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">A repository with a working tree.</param>
    /// <param name="commit">The stash's commit id (stash names shift when stashes are added or dropped).</param>
    /// <param name="pop">Drop the stash once it applied without conflicts.</param>
    /// <param name="restoreIndex">Stage again what was staged when the stash was made.</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <exception cref="StashNotFoundException">No stash has this commit.</exception>
    /// <exception cref="StashFilesInTheWayException">Untracked files of the stash exist in the working tree already.</exception>
    /// <exception cref="FilesInTheWayException">git would overwrite files that it does not track.</exception>
    /// <exception cref="LocalChangesInTheWayException">git would refuse a stash with untracked files because of local changes.</exception>
    /// <exception cref="StashIndexConflictException">The staged part cannot be restored; applying without it may work.</exception>
    /// <exception cref="BinaryAsTextException">The stash is applied, but git changed the bytes of a binary file, so it is not dropped.</exception>
    /// <exception cref="AlwaysChangedException">git takes files of the stash for changed whatever they have; nothing was applied.</exception>
    /// <exception cref="RenamedInCaseException">Without <paramref name="restoreIndex"/> git would have a file under two names that are one on the disk; nothing was applied.</exception>
    /// <exception cref="StashNotDroppedException">The stash is applied, but it could not be deleted, has staged versions that are nowhere else, or has files that are not in the folder as it has them.</exception>
    /// <exception cref="GitRefusedException">git refused, for example because local changes would be overwritten.</exception>
    public static Task<StashApplyResult> ApplyAsync(
        RepositoryWriter writer,
        RepositoryContext repository,
        string commit,
        bool pop,
        bool restoreIndex,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        StagingService.EnsureWorkingTree(repository);
        return writer.RunAsync(repository, async (session, token) =>
        {
            await EnsureInListAsync(session, commit, token);
            var untracked = await EnsureUntrackedFilesFitAsync(session, repository.WorkingTree!, commit, token);
            var changed = await FilesInTheWay.EnsureNoneForStashAsync(session, commit, token);
            EnsureFitTogether(repository, commit, untracked, changed);
            await (restoreIndex
                ? EnsureIndexFitsAsync(session, commit, changed, token)
                : RenamedInCase.EnsureNoneWithoutIndexAsync(session, changed, token));

            var wasUnmerged = await HasUnmergedFilesAsync(session, token);
            List<string> command = ["stash", "apply", "--quiet"];
            List<KeyValuePair<string, string>> settings = [];
            if (restoreIndex)
            {
                command.Add("--index");
            }
            else
            {
                settings.Add(WithoutIndex);
            }

            command.Add(commit);
            var alwaysChanged = await AlwaysChanged.FindAsync(session, changed.ContentsBefore(commit + "^1") with { Commit = null }, token);
            if (alwaysChanged.Count > 0)
            {
                settings.AddRange(AlwaysChanged.MergeSettings);
            }

            if (untracked.Count > 0 || !repository.Capabilities.StashKeepsLocalChanges)
            {
                await FilesInTheWay.EnsureNoLocalChangesForStashAsync(session, commit, alwaysChanged, token);
            }

            // The stash of some files also has what was staged in others, which git does not write when it is staged already.
            FileStamp StampOf(WrittenContent content) => FileStamp.Of(Path.Combine(repository.WorkingTree!, content.Path));
            var before = changed.Contents.Concat(untracked).Select(content => (Content: content, Stamp: StampOf(content))).ToList();
            GitResult result;
            try
            {
                result = await session.RunAsync(command, new WriteInput(null, null, RefusableExitCodes) { ConfigOverrides = settings }, token);
            }
            catch (GitCommandFailedException failed) when (StashIndexConflictException.IsIndexConflict(failed.StandardError))
            {
                throw new StashIndexConflictException(failed.StandardError.Trim(), failed);
            }
            catch (GitCommandFailedException failed) when (session.NotWritten is null)
            {
                if (!CanBeApplied(failed.StandardError) && (wasUnmerged || !await HasUnmergedFilesAsync(session, token)))
                {
                    await ExplainRefusalAsync(failed);
                    throw;
                }

                result = new GitResult(failed.ExitCode, ReadOnlyMemory<byte>.Empty, failed.StandardError);
            }

            var written = before.Where(file => StampOf(file.Content) != file.Stamp).Select(file => file.Content.Path).ToHashSet(StringComparer.Ordinal);
            var isApplied = result.ExitCode == 0
                || (CanBeApplied(result.StandardError)
                    && await IsAppliedAsync(session, commit, changed, untracked, ExistingFiles(result.StandardError), written, token));

            // git reports a conflict and leaves none in the index when it was not sure where the files of a renamed folder belong.
            var isUncertain = !isApplied && !restoreIndex && !wasUnmerged && result.ExitCode == ConflictExitCode && written.Count > 0
                && await IsAppliedAsync(session, commit, changed, untracked, existing: [], written, token);
            if (isApplied || isUncertain)
            {
                if (session.NotWritten is null)
                {
                    var untouched = before.Select(file => file.Content.Path).Except(written, StringComparer.Ordinal);
                    await EnsureAppliedAsItWasAsync(session, commit, [.. before.Select(file => file.Content)], untouched.ToHashSet(StringComparer.Ordinal));
                }

                if (pop && isUncertain)
                {
                    throw StashNotDroppedException.NotCertain();
                }

                if (pop && session.NotWritten is null)
                {
                    if (!restoreIndex && await StashList.FindOnlyStagedAsync(session, commit, changed, token) is { Count: > 0 } staged)
                    {
                        throw StashNotDroppedException.HasStaged(staged);
                    }

                    await DropAppliedAsync(session, commit);
                }

                return new StashApplyResult(Conflicts: false);
            }

            var failure = new GitCommandFailedException(string.Join(' ', command), result.ExitCode, result.StandardError);
            if (StashIndexConflictException.IsIndexConflict(result.StandardError))
            {
                throw new StashIndexConflictException(result.StandardError.Trim(), failure);
            }

            // git applies nothing while files are in conflict already, so those are not conflicts of the stash.
            if (!wasUnmerged && await HasUnmergedFilesAsync(session, token))
            {
                return new StashApplyResult(Conflicts: true);
            }

            await ExplainRefusalAsync(failure);
            throw new GitRefusedException(OutputOf(result), failure);

            bool CanBeApplied(string error) =>
                ExistingFiles(error).Count > 0 || (!restoreIndex && error.Contains(NotUnstaged, StringComparison.Ordinal));

            // The exit code of a refusal is 1 or 128, by the version of git.
            async Task ExplainRefusalAsync(GitCommandFailedException refusal)
            {
                await EnsureNoneAlwaysChangedAsync(session, changed, token);
                if (restoreIndex
                    && !session.Repository.Capabilities.StashMergesIndex
                    && refusal.StandardError.Contains("would be overwritten by merge", StringComparison.Ordinal)
                    && !(await FilesInTheWay.FilesWithChangesAsync(session, token)).Intersect(changed.Files, StringComparer.Ordinal).Any())
                {
                    // Older git restores the staged part first, and then takes files for changed when that has a new .gitattributes.
                    throw new StashIndexConflictException(refusal.StandardError.Trim(), refusal);
                }
            }
        }, cancellationToken);
    }

    /// <summary>The untracked files of a stash that git took for existing ones, when it complained of nothing else.</summary>
    private static List<string> ExistingFiles(string standardError)
    {
        var lines = standardError.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !line.StartsWith("warning: ", StringComparison.Ordinal))
            .ToList();
        return lines is [.. var files, UntrackedNotRestored] && files.All(line => line.EndsWith(AlreadyExists, StringComparison.Ordinal))
            ? files.ConvertAll(line => line[..^AlreadyExists.Length])
            : [];
    }

    /// <summary>
    /// Whether a stash is applied although git ended with an error. A file whose deletion was staged while it stayed in the folder
    /// is among the tracked and among the untracked files of a stash. git brings it back with the tracked ones and then finds
    /// that it exists. Older git says the same before it has brought back anything, so only the files count. That also goes for
    /// what older git says when it only could not unstage a new file.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="stash">The commit of the stash.</param>
    /// <param name="changed">Its changed files.</param>
    /// <param name="untracked">Its untracked files.</param>
    /// <param name="existing">The untracked ones that git found.</param>
    /// <param name="written">The files that git wrote; it leaves one alone that is as in the stash already.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    private static async Task<bool> IsAppliedAsync(
        WriteSession session,
        string stash,
        TreeChanges changed,
        IReadOnlyList<WrittenContent> untracked,
        List<string> existing,
        HashSet<string> written,
        CancellationToken cancellationToken)
    {
        var staged = await TreeChanges.BetweenAsync(session, stash + "^1", stash + "^2", cancellationToken);
        var twice = untracked.Intersect(changed.Contents.Concat(staged.OldContents)).ToList();
        if (existing.Except(twice.Select(content => content.Path), StringComparer.Ordinal).Any() || await HasUnmergedFilesAsync(session, cancellationToken))
        {
            return false;
        }

        // git does not look at a file whose change is staged already.
        var workingTree = session.Repository.WorkingTree!;
        var others = (await TreeChanges.ToIndexAsync(session, stash, cancellationToken)).Files.ToHashSet(StringComparer.Ordinal);
        var contents = changed.Contents.Where(content => others.Contains(content.Path)).Union(untracked).ToList();
        return contents.TrueForAll(content => UnseenFiles.IsFile(workingTree, content.Path))
            && changed.Deleted.Where(others.Contains).All(file => FileType.Of(Path.Combine(workingTree, file)) == FileKind.Missing)
            && (await FindOthersAsync(session, contents.FindAll(content => !written.Contains(content.Path)), cancellationToken)).Count == 0;
    }

    /// <summary>The files that have another content than given; for a link that is not certain.</summary>
    private static async Task<IReadOnlyList<string>> FindOthersAsync(WriteSession session, List<WrittenContent> contents, CancellationToken cancellationToken)
    {
        var ids = await FileObjectId.AsStoredAsync(session, [.. contents.Where(content => !content.IsLink).Select(content => content.Path)], cancellationToken);
        return [.. contents.Where(content => ids.GetValueOrDefault(content.Path) != content.ObjectId).Select(content => content.Path)];
    }

    /// <summary>Compares the files with a stash that git has just applied.</summary>
    /// <param name="session">The write.</param>
    /// <param name="stash">The commit of the stash.</param>
    /// <param name="contents">What the stash has.</param>
    /// <param name="untouched">The files that git left as they were, because their contents were staged already.</param>
    /// <exception cref="BinaryAsTextException">git changed the bytes of a binary file.</exception>
    /// <exception cref="StashNotDroppedException">A file has other bytes than the stash and git does not see it, a file is not there, or that is not certain.</exception>
    private static async Task EnsureAppliedAsItWasAsync(WriteSession session, string stash, IReadOnlyList<WrittenContent> contents, HashSet<string> untouched)
    {
        WrittenComparison compared;
        try
        {
            compared = await BinaryAsText.CompareAsync(session, stash + "^1", contents, CancellationToken.None);
        }
        catch (Exception exception) when (exception is GitCommandFailedException or GitTimeoutException or IOException or UnauthorizedAccessException)
        {
            throw StashNotDroppedException.NotCompared(exception);
        }

        if (compared.Converted.Where(file => !untouched.Contains(file)).ToList() is { Count: > 0 } damaged)
        {
            throw BinaryAsTextException.Applied(damaged);
        }

        if (compared.Converted.Count > 0)
        {
            throw StashNotDroppedException.NotWritten(compared.Converted, [.. compared.Converted.Except(compared.NoLongerConverted)], session.Repository);
        }

        if (compared.Absent.Count > 0)
        {
            throw StashNotDroppedException.NotFound(compared.Absent);
        }
    }

    /// <summary>
    /// Checks that git can restore what a stash has staged. Older git takes everything out of the index before it does, and then
    /// refuses the stash because the index is not as it was. A staged version that differs from the file would then be nowhere.
    /// No git restores what was staged of a file with local changes, and it finds that out after it has applied the rest.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="stash">The commit of the stash.</param>
    /// <param name="changed">What it changes in the folder; git refuses local changes of those files before it does anything.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="StashIndexConflictException">Something else is staged, or a file has local changes.</exception>
    private static async Task EnsureIndexFitsAsync(WriteSession session, string stash, TreeChanges changed, CancellationToken cancellationToken)
    {
        var staged = await TreeChanges.BetweenAsync(session, stash + "^1", stash + "^2", cancellationToken);
        if (!staged.IsAny)
        {
            return;
        }

        var restored = await TreeChanges.ToIndexAsync(session, stash + "^2", cancellationToken);
        if (!restored.IsAny)
        {
            return;
        }

        if (!session.Repository.Capabilities.StashMergesIndex && (await TreeChanges.ToIndexAsync(session, "HEAD", cancellationToken)).IsAny)
        {
            throw new StashIndexConflictException($"git {session.Repository.Capabilities.Version} restores staged changes only when nothing else is staged.");
        }

        // The index of older git would have a file and a folder of the same name after it.
        if (!session.Repository.Capabilities.StashMergesIndex && FindInPlace(staged, restored) is { Count: > 0 } inPlace)
        {
            throw new StashIndexConflictException($"The stash has staged changes of {FilesInTheWayException.Name(inPlace)}. A file is in place of a folder there now, or the other way round.");
        }

        // A deleted file does not stop git, but something else in its place does.
        var workingTree = session.Repository.WorkingTree!;
        var files = staged.Files.Intersect(restored.Files, StringComparer.Ordinal).Except(changed.Files, StringComparer.Ordinal)
            .Where(file => UnseenFiles.IsFile(workingTree, file) || UnseenFiles.ObstacleOf(workingTree, file) is not null)
            .ToList();
        if (files.Count > 0
            && (await FilesInTheWay.FilesWithChangesAsync(session, cancellationToken)).Intersect(files, StringComparer.Ordinal).ToList() is { Count: > 0 } local)
        {
            throw new StashIndexConflictException($"The stash has staged changes of {FilesInTheWayException.Name(local)}, which {(local.Count == 1 ? "has" : "have")} other changes in the folder.");
        }
    }

    /// <summary>The files that a stash has staged in place of a folder in the index, or in a folder in place of a file.</summary>
    /// <param name="staged">What was staged.</param>
    /// <param name="restored">What changes from the index of the stash to the current one.</param>
    private static List<string> FindInPlace(TreeChanges staged, TreeChanges restored)
    {
        var kept = restored.Added.Except(staged.Deleted, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        var directories = kept.SelectMany(RepositoryPath.DirectoriesOf).ToHashSet(StringComparer.Ordinal);
        return [.. staged.Written.Select(file => file.Path).Where(file => directories.Contains(file) || RepositoryPath.DirectoriesOf(file).Any(kept.Contains))];
    }

    /// <summary>Finds the files because of which git never applies the stash, so that its message does not send the user in circles.</summary>
    /// <exception cref="AlwaysChangedException">There are some.</exception>
    private static async Task EnsureNoneAlwaysChangedAsync(WriteSession session, TreeChanges stash, CancellationToken cancellationToken)
    {
        var stashed = stash.Files.ToHashSet(StringComparer.Ordinal);
        var local = await TreeChanges.FromWorkingTreeAsync(session, to: null, cancellationToken);
        var changed = local with { Contents = [.. local.Contents.Where(content => stashed.Contains(content.Path))] };
        if (await AlwaysChanged.FindAsync(session, changed, cancellationToken) is { Count: > 0 } found)
        {
            throw AlwaysChangedException.NotApplied(found);
        }
    }

    /// <summary>Deletes a stash. Its commit stays in the object database until git prunes it.</summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">The repository.</param>
    /// <param name="commit">The stash's commit id.</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <exception cref="StashNotFoundException">No stash has this commit.</exception>
    /// <exception cref="StashNotDroppedException">Other programs kept changing the list of stashes.</exception>
    public static Task DropAsync(RepositoryWriter writer, RepositoryContext repository, string commit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentException.ThrowIfNullOrEmpty(commit);
        return writer.RunAsync(repository, (session, _) => StashList.DropAsync(session, commit), cancellationToken);
    }

    /// <summary>
    /// Adds changes that no list shows to the list of stashes: those that git put aside for a merge and did not bring back
    /// (<see cref="RepositoryStatus.LeftStash"/>), or a stash that is missing in the list. No file changes.
    /// </summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">The repository.</param>
    /// <param name="commit">The commit with the changes.</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <exception cref="StashNotFoundException">git has other changes put aside now, or none, a merge in progress brings them back, or the stash is in the list.</exception>
    /// <exception cref="GitRefusedException">git did not add a stash that is missing in the list.</exception>
    public static Task KeepAsync(RepositoryWriter writer, RepositoryContext repository, string commit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentException.ThrowIfNullOrEmpty(commit);
        return writer.RunAsync(repository, async (session, token) =>
        {
            if (await AutoStash.LeftBehindAsync(session, token) == commit)
            {
                await AutoStash.KeepLeftBehindAsync(session, commit);
            }
            else if ((await StashService.ListAsync(repository, token)).Any(stash => !stash.IsListed && stash.Commit.Id == commit))
            {
                await UnlistedStashes.AddToListAsync(session, commit);
            }
            else
            {
                throw new StashNotFoundException(commit);
            }
        }, cancellationToken);
    }

    private static async Task EnsureInListAsync(WriteSession session, string commit, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(commit);
        if (!(await StashList.ReadAsync(session, cancellationToken)).Contains(commit))
        {
            throw new StashNotFoundException(commit);
        }
    }

    private static async Task DropAppliedAsync(WriteSession session, string commit)
    {
        try
        {
            await StashList.DropAsync(session, commit);
        }
        catch (StashNotFoundException)
        {
            // Another program has deleted it meanwhile.
        }
        catch (Exception exception) when (exception is GitCommandFailedException or RepositoryLockedException or GitTimeoutException or StashNotDroppedException)
        {
            throw new StashNotDroppedException(exception);
        }
    }

    private static Task<string?> StashTipAsync(WriteSession session, CancellationToken cancellationToken) =>
        session.ResolveAsync(StashList.Ref, cancellationToken);

    /// <summary>
    /// git checks the paths of a stash with untracked files only after it created the stash: a path missing from the
    /// index or the working tree would leave a stash behind that may not apply.
    /// </summary>
    private static async Task EnsureStashableAsync(WriteSession session, string workingTree, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        bool IsMissing(string path) => FileType.Of(RepositoryPath.ResolveInWorkingTree(workingTree, path)) == FileKind.Missing;

        var isSelected = Selection(paths);
        var removed = await ReadPathsAsync(session, ["diff", "--cached", "--name-only", "--no-renames", "--diff-filter=D", "-z"], cancellationToken);
        var added = await ReadPathsAsync(session, ["diff", "--cached", "--name-only", "--no-renames", "--diff-filter=A", "-z"], cancellationToken);
        if (removed.Concat(added.Where(IsMissing)).FirstOrDefault(isSelected) is { } halfStaged)
        {
            throw new PathNotStashableException(halfStaged, "a staged deletion, or a staged new file that was deleted, cannot be stashed on its own. Unstage it first.");
        }

        var missing = paths.Where(IsMissing).ToList();
        if (missing.Count > 0)
        {
            var deleted = await ReadPathsAsync(session, ["ls-files", "--deleted", "-z"], cancellationToken);
            var gone = missing.Find(path => !deleted.Any(file => file == path || file.StartsWith(path + "/", StringComparison.Ordinal)));
            if (gone is not null)
            {
                throw new PathNotStashableException(gone, "it does not exist any more.");
            }
        }
    }

    /// <summary>
    /// git makes the stash first. With a file that it then cannot take out of the working tree it stops: the stash is there,
    /// and some files are still changed, others deleted. With a file that it converts as text the stash has other bytes.
    /// </summary>
    /// <returns>
    /// The files that the stash takes: changed, deleted and untracked ones; and whether there are repositories among them,
    /// which git does not put into a stash, or stops at when they have no commit.
    /// </returns>
    private static async Task<(IReadOnlyList<string> Files, bool LeavesOut)> EnsureNotHeldAsync(
        WriteSession session,
        string workingTree,
        IReadOnlyList<string>? paths,
        bool includeUntracked,
        bool evenIfFiltered,
        CancellationToken cancellationToken)
    {
        if (await session.ResolveAsync("HEAD", cancellationToken) is null)
        {
            return ([], LeavesOut: false);
        }

        var changed = TreeChanges.FromWorkingTreeAsync(session, "HEAD", cancellationToken);
        var untracked = includeUntracked
            ? ReadPathsAsync(session, ["ls-files", "--others", "--exclude-standard", "-z"], cancellationToken)
            : Task.FromResult<IReadOnlyList<string>>([]);
        await Task.WhenAll(changed, untracked);
        var changes = changed.Result;
        var isStashed = paths is null ? _ => true : Selection(paths);
        var tracked = changes.Written.Select(file => file.Path).Concat(changes.Deleted).Where(isStashed).ToList();
        var newFiles = untracked.Result.Where(file => isStashed(file) && !IsRepository(file)).ToList();
        var files = tracked.Union(newFiles, StringComparer.Ordinal).ToList();
        var repositories = untracked.Result.Where(file => isStashed(file) && IsRepository(file)).Select(file => file.TrimEnd('/')).ToList();
        if (repositories.Find(repository => files.Count == 0 || paths?.Any(path => path.TrimEnd('/') == repository) == true) is { } selected)
        {
            throw new PathNotStashableException(selected, "it is a repository of its own, whose files git does not put into a stash.");
        }

        await RenamedInCase.EnsureNoneAsync(
            session, changes with { Deleted = [.. changes.Deleted.Where(isStashed)] }, newFiles, cancellationToken);
        await HeldFiles.EnsureNoneAsync(workingTree, files, cancellationToken);
        LongNames.EnsureNone(workingTree, files);
        await BinaryAsText.EnsureNoneAsync(session, files, commit: null, cancellationToken);
        if (newFiles.Exists(GitAttributes.IsFile))
        {
            // git brings untracked files back last, so the others come back without those attributes.
            await BinaryAsText.EnsureNoneAsync(session, files, changes.Commit, cancellationToken);
        }

        await EnsureConvertedBackAsync(session, workingTree, tracked, newFiles, cancellationToken);
        session.Space.AddStashed(files, andBack: false);
        var reset = changes with
        {
            Contents = [.. changes.Contents.Where(content => isStashed(content.Path))],
            Commit = GitAttributes.SourceWithout(files, changes.Commit),
        };
        await WrittenContents.PrepareForChangedAsync(
            session,
            reset,
            cancellationToken);
        await AlwaysChanged.EnsureNoneAsync(session, reset, byUser: true, cancellationToken);
        if (changes.Written.Any(file => GitAttributes.IsFile(file.Path) && !isStashed(file.Path))
            && await GitAttributes.FindOtherwiseInIndexAsync(session, files, cancellationToken) is [var otherwise, ..])
        {
            throw new PathNotStashableException(
                otherwise, "git would bring it back as .gitattributes said before you changed it. Stage .gitattributes first, or stash all changes.");
        }

        if (paths is not null && reset.Commit is not null && await AlwaysChanged.FindWrittenWithOldAttributesAsync(session, reset, cancellationToken) is [var file, ..])
        {
            throw new PathNotStashableException(
                file, "git would write it as the .gitattributes says that goes into the same stash, so it would stay changed and the stash could not be applied. Stash all changes, or .gitattributes on its own.");
        }

        if (!evenIfFiltered)
        {
            await FilteredAway.EnsureNoneAsync(session, files, reset.Contents, byUser: true, cancellationToken);
        }

        return (files, LeavesOut: repositories.Count > 0);
    }

    /// <summary>
    /// git stores all files by the <c>.gitattributes</c> of the working tree, but brings the tracked ones back before it has
    /// the untracked ones, and older git may do it the other way round. A <c>.gitattributes</c> that comes later than a file
    /// does not count for it, so the file would come back as the filter has stored it, or in another encoding.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="workingTree">The top level.</param>
    /// <param name="tracked">The changed files that the stash takes.</param>
    /// <param name="untracked">The untracked ones.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="PathNotStashableException">There is such a file.</exception>
    private static async Task EnsureConvertedBackAsync(
        WriteSession session, string workingTree, List<string> tracked, List<string> untracked, CancellationToken cancellationToken)
    {
        var added = untracked.FindAll(GitAttributes.IsFile);
        var stored = tracked.FindAll(file => added.Exists(attributes => GitAttributes.Counts(attributes, file)) && FileType.Of(Path.Combine(workingTree, file)) == FileKind.Regular);
        if (await GitAttributes.FindOtherwiseConvertedInIndexAsync(session, stored, cancellationToken) is [var file, ..])
        {
            throw new PathNotStashableException(
                file, "git would bring it back before .gitattributes, so without the filter or encoding with which it stores it. Stage .gitattributes first.");
        }

        var changed = session.Repository.Capabilities.StashWritesUntrackedLast ? [] : tracked.FindAll(GitAttributes.IsFile);
        if (untracked.Find(path => changed.Exists(attributes => GitAttributes.Counts(attributes, path))) is { } early)
        {
            throw new PathNotStashableException(
                early, $"git {session.Repository.Capabilities.Version} would bring it back as .gitattributes said before you changed it. Commit .gitattributes first, or stash it on its own.");
        }
    }

    /// <summary>git lists untracked files one by one, but a repository inside this one as a directory.</summary>
    private static bool IsRepository(string untracked) => untracked.EndsWith('/');

    /// <summary>Whether a file is one of the paths or below one of them.</summary>
    private static Func<string, bool> Selection(IReadOnlyList<string> paths)
    {
        var selected = paths.ToHashSet(StringComparer.Ordinal);
        return file => selected.Contains(file) || RepositoryPath.DirectoriesOf(file).Any(selected.Contains);
    }

    /// <summary>
    /// git restores the untracked files of a stash last and overwrites nothing: with one of them in the way it stops
    /// after it applied the other changes, and applying the stash again then fails on those.
    /// </summary>
    /// <returns>The untracked files.</returns>
    private static async Task<IReadOnlyList<WrittenContent>> EnsureUntrackedFilesFitAsync(WriteSession session, string workingTree, string commit, CancellationToken cancellationToken)
    {
        if (await session.ResolveAsync(commit + "^3", cancellationToken) is not { } untracked)
        {
            return [];
        }

        var listed = await session.ReadAsync(["ls-tree", "-r", "-z", "-l", untracked], cancellationToken);
        List<WrittenContent> contents = [.. TreeParser.Parse(listed.StandardOutput.Span).Select(entry => new WrittenContent(entry.Path, entry.ObjectId, entry.Kind == TreeEntryKind.Symlink))];
        var files = contents.ConvertAll(content => content.Path);
        await HeldFiles.EnsureNoneAsync(workingTree, files, cancellationToken);
        LongNames.EnsureNone(workingTree, files);
        var inTheWay = files.Select(file => FilesInTheWay.Find(workingTree, file)).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        if (inTheWay.Count == 0)
        {
            return contents;
        }

        if (!session.Repository.Capabilities.StashWritesUntrackedLast)
        {
            throw new StashFilesInTheWayException(inTheWay);
        }

        // The stash takes away what it deletes before git gets to the untracked files, but leaves a file that git does not
        // track any more. A file it only took out of the index is among its tracked and its untracked files, so git restores
        // that one with the tracked ones. It needs that file itself to be there, not one in place of its folder.
        var changed = await TreeChanges.BetweenAsync(session, commit + "^1", commit, cancellationToken);
        var staged = await TreeChanges.BetweenAsync(session, commit + "^1", commit + "^2", cancellationToken);
        var comparer = UnstorableFiles.IgnoresCase(workingTree) ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var deleted = changed.Deleted.Intersect(await ReadPathsAsync(session, ["ls-files", "-z"], cancellationToken), comparer).ToHashSet(comparer);
        var restored = staged.Deleted.Intersect(files, comparer).ToHashSet(comparer);
        inTheWay.RemoveAll(path => FileType.Of(Path.Combine(workingTree, path)) == FileKind.Directory
            ? HasOnly(deleted, workingTree, path)
            : deleted.Contains(path) || restored.Contains(path));

        // git leaves such a file alone when the stash has it unchanged, so it has to be the same now.
        var unchanged = contents.Intersect(staged.OldContents).ExceptBy(changed.Files, content => content.Path, StringComparer.Ordinal)
            .Where(content => UnseenFiles.IsFile(workingTree, content.Path))
            .ToList();
        inTheWay.AddRange(await FindOthersAsync(session, unchanged, cancellationToken));
        return inTheWay.Count > 0 ? throw new StashFilesInTheWayException(inTheWay) : contents;
    }

    /// <summary>
    /// Checks that all files of a stash can be in one folder. git keeps a new file that was staged and deleted since, and next
    /// to it the untracked file or folder that took its place. It applies the first and then stops at the second. Older git
    /// also stops at a changed file that was taken out of the index, and at a deleted one with something untracked in its
    /// place, because it has written the untracked ones before.
    /// </summary>
    /// <exception cref="StashFilesInTheWayException">They cannot.</exception>
    private static void EnsureFitTogether(RepositoryContext repository, string stash, IReadOnlyList<WrittenContent> untracked, TreeChanges changed)
    {
        if (untracked.Count == 0)
        {
            return;
        }

        var comparer = UnstorableFiles.IgnoresCase(repository.WorkingTree!) ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var written = changed.Written.Select(file => file.Path).ToHashSet(comparer);
        var others = repository.Capabilities.StashWritesUntrackedLast ? written : written.Concat(changed.Deleted).ToHashSet(comparer);
        var directories = others.SelectMany(RepositoryPath.DirectoriesOf).ToHashSet(comparer);
        var displaced = untracked.Select(content => content.Path)
            .Where(file => directories.Contains(file)
                || RepositoryPath.DirectoriesOf(file).Any(others.Contains)
                || (!repository.Capabilities.StashWritesUntrackedLast && written.Contains(file)))
            .ToList();
        if (displaced.Count > 0)
        {
            throw StashFilesInTheWayException.InTheStash(stash, displaced);
        }
    }

    /// <summary>Whether nothing is left of a directory without the files. git does not remove an empty one that it did not empty itself.</summary>
    private static bool HasOnly(HashSet<string> files, string workingTree, string directory)
    {
        var names = Directory.EnumerateFileSystemEntries(Path.Combine(workingTree, directory)).Select(entry => $"{directory}/{Path.GetFileName(entry)}").ToList();
        return names.Count > 0
            && names.TrueForAll(name => FileType.Of(Path.Combine(workingTree, name)) == FileKind.Directory ? HasOnly(files, workingTree, name) : files.Contains(name));
    }

    private static async Task<IReadOnlyList<string>> ReadPathsAsync(WriteSession session, IReadOnlyList<string> command, CancellationToken cancellationToken)
    {
        var result = await session.ReadAsync(command, cancellationToken);
        return Encoding.UTF8.GetString(result.StandardOutput.Span).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    private static async Task<bool> HasUnmergedFilesAsync(WriteSession session, CancellationToken cancellationToken)
    {
        var result = await session.ReadAsync(["ls-files", "--unmerged", "-z"], cancellationToken);
        return !result.StandardOutput.IsEmpty;
    }

    private static string OutputOf(GitResult result)
    {
        var output = Encoding.UTF8.GetString(result.StandardOutput.Span).Trim();
        var error = result.StandardError.Trim();
        return string.Join('\n', new[] { output, error }.Where(part => part.Length > 0));
    }
}

/// <summary>No stash has the given commit (it was dropped or popped in the meantime).</summary>
public sealed class StashNotFoundException(string commit)
    : Exception($"There is no stash {commit[..Math.Min(commit.Length, 12)]}. It may have been dropped or applied in the meantime.");

/// <summary>The changes of a path cannot be stashed on their own.</summary>
public sealed class PathNotStashableException(string path, string reason) : Exception($"Cannot stash {path}: {reason}");

/// <summary>git saved the changes as a stash and then could not take all of them out of the working tree.</summary>
public sealed class StashIncompleteException : Exception
{
    public StashIncompleteException(GitCommandFailedException inner)
        : this("a program has a file or folder open, or it is protected against changes. Close the program and discard what is left", inner?.StandardError, inner)
    {
    }

    public StashIncompleteException(RepositoryLockedException inner)
        : this("another git process worked with the repository at the same time. Discard what is left once it has ended", inner?.Message, inner)
    {
    }

    private StashIncompleteException(string reason, string? output, Exception? inner)
        : base($"The stash holds all of the changes, but git could not finish cleaning the working tree: {reason}; the stash brings the changes back.", inner) =>
        Output = output?.Trim() ?? string.Empty;

    /// <summary>git's explanation (its standard error).</summary>
    public string Output { get; }
}

/// <summary>git ends the operation when it cleans the whole working tree, and no stash keeps it: its commit would lose what it was made from.</summary>
public sealed class OperationNotStashableException(OperationInProgress running)
    : Exception($"A stash of all changes would end the {OperationNames.Of(running)} in progress, and popping it would not bring the {OperationNames.Of(running)} back. Commit or abort it first, or stash only some of the files.")
{
    public OperationInProgress Running => running;
}

/// <summary>Untracked files of a stash cannot be restored because something else is in their place; nothing was applied.</summary>
public sealed class StashFilesInTheWayException : Exception
{
    public StashFilesInTheWayException(IReadOnlyList<string> paths)
        : this(paths, "Untracked files of the stash exist in the working tree already. Nothing was applied: move or delete these files first.")
    {
    }

    private StashFilesInTheWayException(IReadOnlyList<string> paths, string message)
        : base(message) => Paths = paths;

    public IReadOnlyList<string> Paths { get; }

    /// <summary>The untracked files and the others of the stash are in place of each other.</summary>
    internal static StashFilesInTheWayException InTheStash(string stash, IReadOnlyList<string> paths) => new(
        paths,
        "The stash has untracked files in the place of its other files, and git cannot bring back both. Nothing was applied. "
        + $"In a terminal you can get the files one by one: 'git show {stash[..10]}^3:<path>' has an untracked one, 'git show {stash[..10]}:<path>' another.");
}

/// <summary>The staged part of a stash cannot be restored on top of the current index.</summary>
public sealed class StashIndexConflictException(string output, GitCommandFailedException? inner = null)
    : Exception("The staged changes of the stash cannot be restored. Apply it without restoring them: all its changes stay unstaged.", inner)
{
    public string Output => output;

    /// <summary>git's message when <c>--index</c> cannot be applied (stable in the C locale).</summary>
    internal static bool IsIndexConflict(string output) =>
        output.Contains("Try without --index", StringComparison.Ordinal);
}
