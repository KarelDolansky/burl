using System.Text;
using Burl.Core.Content;
using Burl.Core.Git;
using Burl.Core.Parsing;
using Burl.Core.Repositories;
using Burl.Core.Submodules;

namespace Burl.Core.Writing;

/// <summary>
/// Checked before every write that brings files of commits into the working tree. git refuses to overwrite an untracked
/// file, but takes an ignored one as expendable: it overwrites it without a word, and deletes it when the branch is left
/// again. Such a file is often the only copy, like a <c>.env</c> that was tracked once. A stash, <c>rebase.autoStash</c> and a
/// merge that git refuses run <c>reset --hard</c>, which destroys all <see cref="UnseenFiles"/>.
/// </summary>
internal static class FilesInTheWay
{
    private static readonly IReadOnlySet<int> NoneExitCodes = new HashSet<int> { 0, 1 };

    /// <summary>
    /// Finds the files that abort and skip replace: they make the index and working tree match a commit whatever these
    /// hold, also files that git was told not to look at. The caller copies the files first, because the way out of an
    /// operation should stay open.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="commit">The commit.</param>
    /// <param name="onlyDifferences">git writes only files that differ between the index and the commit, as it does unless it ends a rebase.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">A directory is in place of a file, or a file in place of a directory.</exception>
    public static async Task<IReadOnlyList<string>> OfResetAsync(WriteSession session, string commit, bool onlyDifferences, CancellationToken cancellationToken)
    {
        var written = await TreeChanges.NotInIndexAsync(session, commit, cancellationToken);
        var found = await FindAsync(session, written, renamed: null, cancellationToken);
        var unseen = await UnseenFiles.ReadAsync(session, withHead: false, cancellationToken);
        var others = found
            .Where(path => !written.Contains(new WrittenFile(path, IsSubmodule: false))
                || FileType.Of(Path.Combine(session.Repository.WorkingTree!, path)) is not (FileKind.Regular or FileKind.SymbolicLink))
            .ToList();
        var changes = await TreeChanges.ToIndexAsync(session, commit, cancellationToken);
        var replaced = changes.Files.ToHashSet(StringComparer.Ordinal);
        ThrowIfAny([.. others, .. unseen.Displaced.Where(file => !onlyDifferences || replaced.Contains(file.File)).Select(file => file.Obstacle)]);
        var created = changes.Written.Select(file => file.Path).Except(changes.Added).Concat(changes.Deleted);
        if (!onlyDifferences)
        {
            replaced.UnionWith(await ChangedFilesAsync(session, from: null, cancellationToken));
            created = created.Concat(await TrackedFilesAsync(session, cancellationToken));
        }

        await HeldFiles.EnsureNoneAsync(session.Repository.WorkingTree!, replaced, cancellationToken);
        LongNames.EnsureNone(session.Repository.WorkingTree!, created);
        await WrittenContents.PrepareForCheckoutAsync(session, changes.ContentsBefore(commit), cancellationToken);
        return [.. found, .. unseen.Marked, .. unseen.Skipped];
    }

    /// <summary>Checks a switch to a commit, which leaves alone what HEAD and the commit have in common, so also a file whose removal is staged.</summary>
    /// <param name="session">The write.</param>
    /// <param name="commit">The commit.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">Files that git does not track are in the way, or staged ones that it would drop.</exception>
    public static async Task EnsureNoneForCheckoutAsync(WriteSession session, string commit, CancellationToken cancellationToken)
    {
        var index = await TreeChanges.FromIndexAsync(session, commit, cancellationToken);
        var files = index.NewFiles;
        if (!await ExistsAsync(session, "HEAD", cancellationToken))
        {
            await EnsureNoneStagedInPlaceAsync(session, index, index, cancellationToken);
            await EnsureNoneAsync(session, files, renamed: null, cancellationToken);
            await PrepareAllAsync(session, commit, cancellationToken);
            return;
        }

        var changes = await TreeChanges.BetweenAsync(session, "HEAD", commit, cancellationToken);
        files.IntersectWith(changes.Written);
        await EnsureNoneStagedInPlaceAsync(session, index, changes, cancellationToken);
        await EnsureNoneDisplacedAsync(session, changes.Written, cancellationToken);
        await EnsureWritableAsync(session, [changes], cancellationToken);
        await EnsureNoneAsync(session, files, renamed: null, cancellationToken);
        await WrittenContents.PrepareForCheckoutAsync(session, changes, cancellationToken);
    }

    /// <summary>
    /// Checks a merge or fast-forward: a file that only the current branch removed stays removed. Whatever makes git refuse
    /// a real merge, it then resets the working tree and brings back only what a stash has, and nothing when it cannot
    /// replace one of the files. So a merge that git would refuse is not started.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="commit">Full id of the merged commit.</param>
    /// <param name="fastForward">What git is told about a fast-forward.</param>
    /// <param name="stashes">git puts local changes aside first.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">Files that git does not track are in the way, or staged ones that it would drop.</exception>
    /// <exception cref="MarkedFilesChangedException">git could refuse the merge and then reset files whose changes it does not see.</exception>
    /// <exception cref="LocalChangesInTheWayException">git would refuse the merge because of local changes.</exception>
    /// <exception cref="FilesHeldException">git could not replace or delete some of the files.</exception>
    /// <exception cref="IdentityMissingException">git would refuse the merge because <c>user.name</c> or <c>user.email</c> is not set.</exception>
    public static async Task EnsureNoneForMergeAsync(WriteSession session, string commit, FastForward fastForward, bool stashes, CancellationToken cancellationToken)
    {
        var index = await TreeChanges.FromIndexAsync(session, commit, cancellationToken);
        var files = index.NewFiles;
        if (!await ExistsAsync(session, "HEAD", cancellationToken))
        {
            await EnsureNoneStagedInPlaceAsync(session, index, index, cancellationToken);
            await EnsureNoneAsync(session, files, renamed: null, cancellationToken);
            await PrepareAllAsync(session, commit, cancellationToken);
            return;
        }

        var bases = await MergeBasesAsync(session, "HEAD", commit, cancellationToken);
        var isAhead = bases is [var only] && only == await HeadAsync(session, cancellationToken);
        if (bases.Contains(commit) || (fastForward == FastForward.Only && !isAhead))
        {
            return;
        }

        var steps = new List<MergeStep>();
        foreach (var common in bases)
        {
            steps.Add(new MergeStep(common, commit, await TreeChanges.BetweenAsync(session, common, commit, cancellationToken)));
        }

        if (steps.Count > 0)
        {
            files.IntersectWith(WrittenBy(steps));
        }

        await EnsureNoneAsync(session, files, new RenamedDirectories("HEAD", steps), cancellationToken);
        var settings = await MergeSettings.ReadAsync(session, fastForward, cancellationToken);
        await EnsureWritableAsync(session, steps, cancellationToken);
        if (isAhead && !settings.PreventFastForward && !stashes)
        {
            await EnsureNoneStagedInPlaceAsync(session, index, steps[0].Changes, cancellationToken);
            await EnsureNoneDisplacedAsync(session, steps[0].Changes.Written, cancellationToken);
            await WrittenContents.PrepareForCheckoutAsync(session, steps[0].Changes, cancellationToken);
            return;
        }

        if (!isAhead || fastForward == FastForward.Never)
        {
            await CommitterIdentity.EnsureKnownAsync(session, cancellationToken);
        }

        var unseen = await UnseenFiles.ReadAsync(session, withHead: true, cancellationToken);
        ThrowIfAny([.. unseen.Displaced.Select(file => file.Obstacle)]);

        // A merge that git refuses itself resets the files and brings back only the changes that it sees, not always byte for byte.
        var moves = unseen.Hidden.Any() || settings.IsOlder ? MovedFiles.Possible : MovedFiles.DetectedOrInFolder;
        var hasChanges = await EnsureNoLocalChangesInTheWayAsync(
            session, commit, unseen, steps, moves, mayHaveChanges: stashes || (settings.HasOwnOptions && (isAhead || !settings.IsOlder)), cancellationToken);
        session.MergeMayLoseChanges = hasChanges && !stashes && (session.Repository.Capabilities.MergeRollsBack || settings.HasOwnOptions);
        if (!settings.HasOwnOptions && !stashes)
        {
            session.MarkedAtMerge = session.Repository.Capabilities.MergeRollsBack ? unseen.Marked : [];
            await PrepareAsync();
            return;
        }

        if (unseen.Marked.Count > 0)
        {
            throw new MarkedFilesChangedException(unseen.Marked);
        }

        // A strategy such as ours can leave out what the commit changes.
        await EnsureResettableAsync(session, stashes && !settings.HasOwnOptions ? commit : null, cancellationToken);
        if (stashes)
        {
            await EnsureNothingIsOnlyStagedAsync(session, cancellationToken);
        }

        await PrepareAsync();

        Task PrepareAsync() => WrittenContents.PrepareForMergeAsync(
            session,
            [.. steps.Select(step => step.Changes)],
            bases is [var common] ? async () => [await TreeChanges.BetweenAsync(session, common, "HEAD", cancellationToken)] : null,
            cancellationToken);
    }

    /// <summary>
    /// Checks a write that takes everything out of the index and leaves the files as they are, also by an automatic stash,
    /// which git brings back without the index. What is staged of a file that was changed or deleted since is then nowhere.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">There are such files.</exception>
    public static async Task EnsureNothingIsOnlyStagedAsync(WriteSession session, CancellationToken cancellationToken)
    {
        var staged = (await TreeChanges.ToIndexAsync(session, "HEAD", cancellationToken)).Contents.Select(content => content.Path).ToList();
        if (staged.Count > 0
            && staged.Intersect(await FilesWithChangesAsync(session, cancellationToken), StringComparer.Ordinal).ToList() is { Count: > 0 } changed)
        {
            throw new FilesInTheWayException([.. changed.Order(StringComparer.Ordinal)], InTheWay.OnlyStaged);
        }
    }

    /// <summary>
    /// Checks a write that puts paths of the index back to HEAD. What is staged of a file that was deleted since would then be
    /// nowhere. One that was changed since is still there, and staging a part of it and taking it back is usual.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="paths">The files or directories.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">There are such files, also those whose deletion git does not show.</exception>
    public static async Task EnsureNoneIsOnlyStagedAsync(WriteSession session, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        var selected = paths.ToHashSet(StringComparer.Ordinal);

        // git takes a staged file out of the index too when a file of HEAD comes back below it.
        var directories = paths.SelectMany(RepositoryPath.DirectoriesOf).ToHashSet(StringComparer.Ordinal);
        await EnsureNoneIsOnlyCopyAsync(
            session,
            file => selected.Contains(file) || directories.Contains(file) || RepositoryPath.DirectoriesOf(file).Any(selected.Contains),
            InTheWay.DeletedSinceStaged,
            InTheWay.StagedAndNotShown,
            cancellationToken);
    }

    /// <summary>
    /// Checks a write that gives up an operation in progress and resets the index with it. The files are copied before, but
    /// one that was deleted after it was staged is only in the index.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="readInCommitAsync">Tells which of the files are staged as in the commit that is being applied, which keeps them.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">There are such files, and no commit has what is staged.</exception>
    public static async Task EnsureNoneIsGivenUpAsync(
        WriteSession session,
        Func<IReadOnlyList<string>, Task<IReadOnlySet<string>>> readInCommitAsync,
        CancellationToken cancellationToken)
    {
        var staged = await TreeChanges.StagedAsync(session, cancellationToken);
        var gone = NotInFolder(session, staged.Contents);
        var deleted = await DeletedOfAsync(session, gone, cancellationToken);
        var marked = await UnseenFiles.MarkedOfAsync(session, [.. gone.Intersect(NotInHead(staged).Select(content => content.Path), StringComparer.Ordinal)], cancellationToken);
        if (deleted.Count + marked.Count == 0)
        {
            return;
        }

        var inCommit = await readInCommitAsync([.. deleted, .. marked]);
        foreach (var (files, kind) in new[] { (deleted, InTheWay.DeletedSinceStaged), (marked, InTheWay.StagedAndMarked) })
        {
            if (files.Where(file => !inCommit.Contains(file)).ToList() is { Count: > 0 } lost)
            {
                throw new FilesInTheWayException(lost, kind);
            }
        }
    }

    /// <summary>
    /// Checks files that are staged. Where one stands in place of a folder in the index, or in a folder in place of a file, git
    /// takes the other out of the index. Its deletion is staged only when the user chose it too, or a folder that has it.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="paths">The files or directories.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">There are such staged files.</exception>
    public static async Task EnsureNoneIsReplacedInIndexAsync(WriteSession session, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        var workingTree = session.Repository.WorkingTree!;
        var selected = paths.ToHashSet(StringComparer.Ordinal);
        var directories = paths.SelectMany(RepositoryPath.DirectoriesOf).ToHashSet(StringComparer.Ordinal);
        await EnsureNoneIsOnlyCopyAsync(
            session,
            file => !selected.Contains(file)
                && (directories.Contains(file)
                    || (RepositoryPath.DirectoriesOf(file).Where(selected.Contains).ToList() is { Count: > 0 } above
                        && above.All(directory => UnseenFiles.IsFile(workingTree, directory)))),
            InTheWay.StagedInPlace,
            InTheWay.StagedInPlace,
            cancellationToken);
    }

    /// <summary>Checks a new stash: git makes it and then resets the working tree, or the paths it is for.</summary>
    /// <param name="session">The write.</param>
    /// <param name="paths">The files or directories to stash; null for everything.</param>
    /// <param name="includeUntracked">Untracked files are stashed too. A file in place of a directory is then one of them, and applying the stash deletes the directory first.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">Files that git does not track are in place of tracked ones; the stash would not have them, or could not be applied.</exception>
    /// <exception cref="MarkedFilesChangedException">git would reset files whose changes it does not see.</exception>
    public static async Task EnsureNoneForNewStashAsync(WriteSession session, IReadOnlyList<string>? paths, bool includeUntracked, CancellationToken cancellationToken)
    {
        if (!await ExistsAsync(session, "HEAD", cancellationToken))
        {
            return;
        }

        var unseen = await UnseenFiles.ReadAsync(session, withHead: true, cancellationToken);
        var displaced = unseen.Displaced.Where(file => paths is null || paths.Any(path => IsConcerned(file, path))).ToList();
        if (includeUntracked && displaced.Any(file => file.Obstacle != file.File))
        {
            var listed = await session.ReadAsync(["ls-files", "--others", "--exclude-standard", "-z"], cancellationToken);
            var stashed = Encoding.UTF8.GetString(listed.StandardOutput.Span).Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Where(file => paths is null || paths.Any(path => IsAtOrBelow(file, path)))
                .ToHashSet(StringComparer.Ordinal);
            displaced.RemoveAll(file => !file.IsMarked && stashed.Contains(file.Obstacle));
        }

        // The stash has a new file as it is staged, together with the untracked files in its place, and cannot be applied.
        var staged = (await UnseenFiles.ReadAsync(session, withHead: false, cancellationToken)).Displaced
            .Where(file => paths is null || paths.Any(path => IsConcerned(file, path)))
            .ExceptBy(unseen.Displaced.Select(file => file.File), file => file.File, StringComparer.Ordinal);
        ThrowIfAny([.. displaced.Concat(staged).Select(file => file.Obstacle)]);
        if (paths is null && unseen.Marked.Count > 0)
        {
            throw new MarkedFilesChangedException(unseen.Marked);
        }

        static bool IsConcerned(DisplacedFile file, string path) =>
            IsAtOrBelow(file.File, path) || IsAtOrBelow(file.Obstacle, path) || IsAtOrBelow(path, file.File);
    }

    /// <summary>Checks files that are replaced by one side of their conflict.</summary>
    /// <param name="session">The write.</param>
    /// <param name="paths">The conflicted files.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">A directory is in place of a file, or something else in place of its directory.</exception>
    public static async Task EnsureNoneForSideAsync(WriteSession session, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        var workingTree = session.Repository.WorkingTree!;
        ThrowIfAny([.. paths.Select(path => UnseenFiles.ObstacleOf(workingTree, path)).OfType<string>()]);
        await HeldFiles.EnsureNoneAsync(workingTree, paths, cancellationToken);
    }

    /// <summary>Checks a stash, whose changes are merged into the working tree.</summary>
    /// <param name="session">The write.</param>
    /// <param name="stash">The commit of the stash.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>What the stash changes; git writes merged files otherwise.</returns>
    /// <exception cref="FilesInTheWayException">Files that git does not track are in the way.</exception>
    public static async Task<TreeChanges> EnsureNoneForStashAsync(WriteSession session, string stash, CancellationToken cancellationToken)
    {
        var step = await StepOfStashAsync(session, stash, cancellationToken);
        await EnsureNoneAsync(session, step.Changes.Written, new RenamedDirectories("HEAD", [step]), cancellationToken);
        await EnsureNoneUnseenAsync(session, [step], cancellationToken);
        await EnsureWritableAsync(session, [step], cancellationToken);

        // git looks at the files that the stash deletes too, and stops half way at one that cannot be there.
        LongNames.EnsureNone(session.Repository.WorkingTree!, step.Changes.Deleted);
        await WrittenContents.PrepareForMergeAsync(session, [step.Changes], readOthers: null, cancellationToken);
        return step.Changes;
    }

    /// <summary>
    /// Checks that no file which a stash writes has local changes. git refuses such a stash too, but it brings back the untracked
    /// files of the stash all the same, and they are in the way of the next try. Older git can also replace such a file when its
    /// folder was renamed. A deleted file does not stop git, unless a directory is in its place, or older git has to make one there.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="stash">The commit of the stash.</param>
    /// <param name="alwaysChanged">Files that git takes for changed whatever they have; they do not count.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="LocalChangesInTheWayException">There are such files.</exception>
    public static async Task EnsureNoLocalChangesForStashAsync(WriteSession session, string stash, IReadOnlyList<string> alwaysChanged, CancellationToken cancellationToken)
    {
        var changed = (await ChangedInFolderAsync(session, cancellationToken)).Except(alwaysChanged, StringComparer.Ordinal).ToList();
        var step = await StepOfStashAsync(session, stash, cancellationToken);
        var written = await WrittenOfAsync(session, changed, stash, [step], MovedFiles.Possible, cancellationToken);
        if (!session.Repository.Capabilities.MergeKeepsLocalChanges)
        {
            var folders = step.Changes.Added.SelectMany(RepositoryPath.DirectoriesOf).ToHashSet(StringComparer.Ordinal);
            written.UnionWith((await FilesWithChangesAsync(session, cancellationToken)).Where(folders.Contains));
        }

        if (written.Count > 0)
        {
            throw new LocalChangesInTheWayException([.. written.Order(StringComparer.Ordinal)], areStaged: false, "stash");
        }
    }

    /// <summary>Checks the changes that git has put aside itself, before the step that brings them back.</summary>
    /// <param name="session">The write.</param>
    /// <param name="stash">The commit with the changes.</param>
    /// <param name="rest">What a rebase applies before; nothing for a merge.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">Files that git does not track are in the way.</exception>
    /// <exception cref="BinaryAsTextException">git would damage binary files.</exception>
    public static async Task EnsureNoneForAutoStashAsync(WriteSession session, string stash, IReadOnlyList<MergeStep> rest, CancellationToken cancellationToken)
    {
        var changes = await EnsureNoneForStashAsync(session, stash, cancellationToken);
        if (await ReturningChanges.AfterRestAsync(session, stash, changes, rest, cancellationToken) is { } returning)
        {
            await BinaryAsText.EnsureNoneComesBackAsync(session, changes.Contents, returning, cancellationToken);
        }
    }

    /// <summary>
    /// Finds the files that changes replace which git has put aside itself and brings back after a reset. The caller copies
    /// them first, like those of <see cref="OfResetAsync"/>.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="stash">The commit of the stash.</param>
    /// <param name="commit">The commit of the reset.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">A directory is in place of a file, or a file in place of a directory.</exception>
    /// <exception cref="BinaryAsTextException">git would damage binary files.</exception>
    public static async Task<IReadOnlyList<string>> OfAutoStashAsync(WriteSession session, string stash, string commit, CancellationToken cancellationToken)
    {
        var step = await StepOfStashAsync(session, stash, cancellationToken);
        var found = await FindAsync(session, step.Changes.Written, new RenamedDirectories(commit, [step]), cancellationToken);
        ThrowIfAny([.. found.Where(path => FileType.Of(Path.Combine(session.Repository.WorkingTree!, path)) is not (FileKind.Regular or FileKind.SymbolicLink)
            || step.Changes.Written.Any(file => file.Path != path && IsAtOrBelow(file.Path, path)))]);
        await EnsureWritableAsync(session, [step], cancellationToken);
        if (await ReturningChanges.AfterAbortAsync(session, stash, step.Changes, cancellationToken) is { } returning)
        {
            await BinaryAsText.EnsureNoneComesBackAsync(session, step.Changes.Contents, returning, cancellationToken);
        }

        await WrittenContents.PrepareForMergeAsync(session, [step.Changes], readOthers: null, cancellationToken);
        return found;
    }

    /// <summary>Checks commits that are cherry-picked or reverted one after another.</summary>
    /// <param name="session">The write.</param>
    /// <param name="commits">The commits.</param>
    /// <param name="reverted">They are reverted.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">Files that git does not track are in the way.</exception>
    public static async Task EnsureNoneForCommitsAsync(WriteSession session, IReadOnlyList<string> commits, bool reverted, CancellationToken cancellationToken)
    {
        if (commits.Count > 0)
        {
            var steps = await TreeChanges.OfAsync(session, commits, reverted, cancellationToken);
            await EnsureNoneAsync(session, WrittenBy(steps), new RenamedDirectories("HEAD", steps), cancellationToken);
            await EnsureNoneUnseenAsync(session, steps, cancellationToken);
            await EnsureWritableAsync(session, steps, cancellationToken);
            await WrittenContents.PrepareForMergeAsync(session, [.. steps.Select(step => step.Changes)], readOthers: null, cancellationToken);
        }
    }

    /// <summary>
    /// Checks that a commit which is cherry-picked or reverted changes no file with local changes. git refuses that too, but
    /// older git does not notice it when a folder was renamed, and replaces the file.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="commit">The commit.</param>
    /// <param name="reverted">It is reverted.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="LocalChangesInTheWayException">There are such files.</exception>
    public static async Task EnsureNoLocalChangesForCommitAsync(WriteSession session, string commit, bool reverted, CancellationToken cancellationToken)
    {
        if (await ChangedInFolderAsync(session, cancellationToken) is not { Count: > 0 } changed)
        {
            return;
        }

        var steps = await TreeChanges.OfAsync(session, [commit], reverted, cancellationToken);
        var moves = (await MergeSettings.ReadAsync(session, FastForward.AsConfigured, cancellationToken)).ChangesReplaced;
        ThrowIfAnyChanged(steps is [{ To: { } to }]
            ? await WrittenOfAsync(session, changed, to, steps, moves, cancellationToken)
            : await TouchedAsync(session, changed, steps, moves, cancellationToken), reverted);
    }

    /// <summary>
    /// Checks the commits that a cherry-pick or revert in progress still applies, like
    /// <see cref="EnsureNoLocalChangesForCommitAsync"/>. Newer git stops at such a file by itself, and leaves it alone.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="commits">The commits.</param>
    /// <param name="reverted">They are reverted.</param>
    /// <param name="skips">git resets the staged files and those with conflicts first.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="LocalChangesInTheWayException">There are such files.</exception>
    public static async Task EnsureNoLocalChangesForRestAsync(WriteSession session, IReadOnlyList<string> commits, bool reverted, bool skips, CancellationToken cancellationToken)
    {
        if (commits.Count == 0
            || !(await MergeSettings.ReadAsync(session, FastForward.AsConfigured, cancellationToken)).IsOlder
            || await ChangedInFolderAsync(session, cancellationToken) is not { Count: > 0 } changed)
        {
            return;
        }

        if (skips)
        {
            changed = [.. changed.Except((await TreeChanges.ToIndexAsync(session, "HEAD", cancellationToken)).Files, StringComparer.Ordinal)];
        }

        ThrowIfAnyChanged(await TouchedAsync(session, changed, await TreeChanges.OfAsync(session, commits, reverted, cancellationToken), MovedFiles.PossibleLater, cancellationToken), reverted);
    }

    /// <summary>Checks a rebase of the current branch. With <c>rebase.autoStash</c> git resets the working tree even when there is nothing to rebase.</summary>
    /// <param name="session">The write.</param>
    /// <param name="onto">Full id of the new base.</param>
    /// <param name="isPull">A pull does it, which has settings of its own.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">Files that git does not track are in the way.</exception>
    /// <exception cref="IdentityMissingException">git would stop at the first commit because <c>user.name</c> or <c>user.email</c> is not set.</exception>
    public static async Task EnsureNoneForRebaseAsync(WriteSession session, string onto, bool isPull, CancellationToken cancellationToken)
    {
        if (!await ExistsAsync(session, "HEAD", cancellationToken))
        {
            await EnsureNoneAsync(session, await TreeChanges.NotInIndexAsync(session, onto, cancellationToken), renamed: null, cancellationToken);
            await PrepareAllAsync(session, onto, cancellationToken);
            return;
        }

        if (await MergeBasesAsync(session, onto, "HEAD", cancellationToken) is [var common] && common == onto
            && (await session.ReadAsync(["rev-list", "--merges", "--max-count=1", $"{onto}..HEAD", "--"], cancellationToken)).StandardOutput.IsEmpty)
        {
            // The branch is there already, so git rebases nothing.
            await EnsureNoneDisplacedAsync(session, cancellationToken);
            await EnsureRebaseResetsAsync(session, onto: null, isPull, cancellationToken);
            return;
        }

        await EnsureNoneForHistoryEditAsync(session, onto, "HEAD", isPull, cancellationToken);
    }

    /// <summary>
    /// Checks a rebase that git does in any case: it checks out the base and then applies the commits one by one, so a
    /// file that one of them adds and a later one removes is written too.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="onto">The base; null for a rebase of all commits.</param>
    /// <param name="tip">The last commit that is applied.</param>
    /// <param name="isPull">A pull does it, which has settings of its own.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">Files that git does not track are in the way.</exception>
    /// <exception cref="IdentityMissingException">git would stop at the first commit because <c>user.name</c> or <c>user.email</c> is not set.</exception>
    public static async Task EnsureNoneForHistoryEditAsync(WriteSession session, string? onto, string tip, bool isPull, CancellationToken cancellationToken)
    {
        var steps = await TreeChanges.OfRangeAsync(session, onto is null ? tip : $"{onto}..{tip}", cancellationToken);
        if (steps.Count > 0)
        {
            await CommitterIdentity.EnsureKnownAsync(session, cancellationToken);
        }

        var files = WrittenBy(steps).ToHashSet();
        IReadOnlyList<TreeChanges> own = [.. steps.Select(step => step.Changes)];
        IReadOnlyList<TreeChanges> changes = own;
        if (onto is not null)
        {
            files.UnionWith(await TreeChanges.NotInIndexAsync(session, onto, cancellationToken));
            changes = [.. own, await TreeChanges.BetweenAsync(session, "HEAD", onto, cancellationToken)];
        }

        await EnsureNoneAsync(session, files, new RenamedDirectories(onto, steps), cancellationToken);
        await EnsureNoneDisplacedAsync(session, cancellationToken);
        await EnsureNoneUnseenAsync(session, steps, cancellationToken);
        await EnsureWritableAsync(session, changes, cancellationToken);
        await EnsureRebaseResetsAsync(session, onto, isPull, cancellationToken);
        await WrittenContents.PrepareForMergeAsync(session, changes, () => Task.FromResult(own), cancellationToken);
    }

    /// <summary>Checks the rest of a rebase in progress, whose base is checked out already.</summary>
    /// <param name="session">The write.</param>
    /// <param name="onto">The base.</param>
    /// <param name="tip">The last commit that is applied.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>What the commits change, those that are applied already included.</returns>
    /// <exception cref="FilesInTheWayException">Files that git does not track are in the way.</exception>
    public static async Task<IReadOnlyList<MergeStep>> EnsureNoneForRestOfRebaseAsync(WriteSession session, string onto, string tip, CancellationToken cancellationToken)
    {
        var steps = await TreeChanges.OfRangeAsync(session, $"{onto}..{tip}", cancellationToken);
        await EnsureNoneAsync(session, WrittenBy(steps), new RenamedDirectories("HEAD", steps), cancellationToken);
        await EnsureNoneUnseenAsync(session, steps, cancellationToken);
        await EnsureWritableAsync(session, steps, cancellationToken);
        await WrittenContents.PrepareForMergeAsync(session, [.. steps.Select(step => step.Changes)], readOthers: null, cancellationToken);
        return steps;
    }

    /// <summary>The file itself when it exists, or what stands in place of one of its directories.</summary>
    public static string? Find(string workingTree, string file)
    {
        foreach (var directory in RepositoryPath.DirectoriesOf(file))
        {
            switch (FileType.Of(Path.Combine(workingTree, directory)))
            {
                case FileKind.Missing:
                    return null;
                case FileKind.Directory:
                    break;
                default:
                    return directory;
            }
        }

        return FileType.Of(Path.Combine(workingTree, file)) == FileKind.Missing ? null : file;
    }

    private static async Task<MergeStep> StepOfStashAsync(WriteSession session, string stash, CancellationToken cancellationToken)
    {
        var before = stash + "^1";
        return new MergeStep(before, stash, await TreeChanges.BetweenAsync(session, before, stash, cancellationToken));
    }

    /// <summary>Checks for things in place of any tracked file, before a command that resets the whole working tree.</summary>
    private static async Task EnsureNoneDisplacedAsync(WriteSession session, CancellationToken cancellationToken) =>
        ThrowIfAny([.. (await UnseenFiles.ReadAsync(session, withHead: true, cancellationToken)).Displaced.Select(file => file.Obstacle)]);

    /// <summary>Checks for things in place of the tracked files that are written. git removes a link to a directory for that.</summary>
    private static async Task EnsureNoneDisplacedAsync(WriteSession session, IEnumerable<WrittenFile> written, CancellationToken cancellationToken)
    {
        var displaced = (await UnseenFiles.ReadAsync(session, withHead: false, cancellationToken)).Displaced;
        if (displaced.Count > 0)
        {
            var paths = written.Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
            ThrowIfAny([.. displaced.Where(file => paths.Contains(file.File)).Select(file => file.Obstacle)]);
        }
    }

    /// <summary>Checks for things in place of the tracked files that merges may write, and for changes of them that git does not see.</summary>
    /// <exception cref="MarkedFilesChangedException">There are such changes. With a conflict git replaces a file marked with <c>--skip-worktree</c>.</exception>
    private static async Task EnsureNoneUnseenAsync(WriteSession session, IReadOnlyList<MergeStep> steps, CancellationToken cancellationToken)
    {
        var unseen = await UnseenFiles.ReadAsync(session, withHead: false, cancellationToken);
        var touched = await TouchedAsync(session, [.. unseen.Displaced.Select(file => file.File), .. unseen.Hidden], steps, MovedFiles.PossibleLater, cancellationToken);
        ThrowIfAny([.. unseen.Displaced.Where(file => touched.Contains(file.File)).Select(file => file.Obstacle)]);
        ThrowIfAnyHidden(unseen.Hidden.Where(touched.Contains));
    }

    /// <summary>The files that one of the merges may write or delete: those it changes, and those that it moves.</summary>
    private static async Task<HashSet<string>> TouchedAsync(WriteSession session, List<string> files, IReadOnlyList<MergeStep> steps, MovedFiles moves, CancellationToken cancellationToken)
    {
        var touched = new HashSet<string>(StringComparer.Ordinal);
        if (files.Count == 0)
        {
            return touched;
        }

        var comparer = session.IgnoresCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        foreach (var step in steps)
        {
            var changed = step.Changes.Written.Select(file => file.Path).Concat(step.Changes.Deleted).ToHashSet(comparer);

            // git moves a file away when the other side changes something in a folder of its name.
            changed.UnionWith(step.Changes.Written.SelectMany(file => RepositoryPath.DirectoriesOf(file.Path)));
            touched.UnionWith(files.Where(changed.Contains));
            if (step.From is not null)
            {
                var current = await TreeChanges.ToIndexAsync(session, step.From, cancellationToken);
                if (moves is MovedFiles.Detected or MovedFiles.DetectedOrInFolder)
                {
                    touched.UnionWith(await RenamedAsync(session, step.From, current, step.Changes, files, cancellationToken));
                }

                if (moves != MovedFiles.Detected)
                {
                    touched.UnionWith(await ConcernedByRenamesAsync(session, step, current, files, comparer, moves, isOnly: moves != MovedFiles.PossibleLater && steps.Count == 1, cancellationToken));
                }
            }
        }

        return touched;
    }

    /// <summary>Those of the files that the current side renamed and the other side changed.</summary>
    private static async Task<IEnumerable<string>> RenamedAsync(
        WriteSession session, string from, TreeChanges current, TreeChanges merged, List<string> files, CancellationToken cancellationToken)
    {
        var changed = merged.Files.ToHashSet(StringComparer.Ordinal);
        if (!current.Deleted.Any(changed.Contains) || !current.Added.Intersect(files, StringComparer.Ordinal).Any())
        {
            return [];
        }

        var renames = await TreeChanges.RenamesToIndexAsync(session, from, cancellationToken);
        return files.Intersect(renames.Where(rename => changed.Contains(rename.Key)).Select(rename => rename.Value), StringComparer.Ordinal);
    }

    /// <summary>
    /// Those of the files that a merge may write, move or delete because of a rename. git takes a file for renamed only when its
    /// old name is gone, and a directory only when nothing is left in it, which is never so of the root.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="step">The merge.</param>
    /// <param name="current">What the current side changed since the merge's base.</param>
    /// <param name="files">The files.</param>
    /// <param name="comparer">Compares paths.</param>
    /// <param name="moves">Which files count as renamed.</param>
    /// <param name="isOnly">The index is what the commit is merged into, and no other merge comes before.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    private static async Task<IEnumerable<string>> ConcernedByRenamesAsync(
        WriteSession session, MergeStep step, TreeChanges current, List<string> files, StringComparer comparer, MovedFiles moves, bool isOnly, CancellationToken cancellationToken)
    {
        var merged = step.Changes;

        // A new file of the current side can be a renamed one that the other side changed. git does not look for all of many.
        var isDetected = moves == MovedFiles.DetectedOrInFolder && (long)current.Added.Count * current.Deleted.Count <= (long)TreeChanges.RenameLimit * TreeChanges.RenameLimit;
        var added = !isDetected && current.Deleted.Intersect(merged.Files, StringComparer.Ordinal).Any() ? current.Added.ToHashSet(StringComparer.Ordinal) : [];

        // What one side added to a directory that the other renamed goes to the new one, with the rest of its path.
        HashSet<string>? tracked = null;
        var ends = await FollowingRenamesAsync(merged.Added, current, async directory =>
        {
            tracked ??= (await TrackedFilesAsync(session, cancellationToken)).SelectMany(RepositoryPath.DirectoriesOf).ToHashSet(StringComparer.Ordinal);
            return !tracked.Contains(directory);
        });
        ends.UnionWith(await FollowingRenamesAsync(current.Added, merged, async directory =>
            step.To is null || !await RenamedDirectories.HasAsync(session, step.To, directory, cancellationToken)));
        var concerned = ends.ToHashSet(comparer);
        return files.Where(file => added.Contains(file) || RepositoryPath.DirectoriesOf(file).Select(directory => file[(directory.Length + 1)..]).Append(file).Any(concerned.Contains));

        async Task<HashSet<string>> FollowingRenamesAsync(IReadOnlyList<string> newFiles, TreeChanges other, Func<string, Task<bool>> isGoneAsync)
        {
            var found = new HashSet<string>(StringComparer.Ordinal);
            if (newFiles.Count == 0 || other.Added.Count == 0)
            {
                return found;
            }

            var left = other.Deleted.SelectMany(RepositoryPath.DirectoriesOf).ToHashSet(StringComparer.Ordinal);
            foreach (var moved in newFiles.SelectMany(file => RepositoryPath.DirectoriesOf(file).Where(left.Contains).Select(directory => (Directory: directory, Below: file[(directory.Length + 1)..])))
                .ToLookup(item => item.Directory, item => item.Below, StringComparer.Ordinal))
            {
                if (!isOnly || await isGoneAsync(moved.Key))
                {
                    found.UnionWith(moved.SelectMany(rest => RepositoryPath.DirectoriesOf(rest).Append(rest)));
                }
            }

            return found;
        }
    }

    /// <summary>
    /// Prepares the contents of all files that differ between the index and a commit, when there is no HEAD: git replaces no
    /// file then that is in the index. It is the last of the checks, as every preparation, because it may download.
    /// </summary>
    /// <exception cref="ContentsNotDownloadedException">git has not all contents and could not download them.</exception>
    /// <exception cref="FilterFailedException">A filter that git needs for them failed.</exception>
    /// <exception cref="DiskFullException">They do not fit on the disk.</exception>
    private static async Task PrepareAllAsync(WriteSession session, string commit, CancellationToken cancellationToken) =>
        await WrittenContents.PrepareForCheckoutAsync(session, await TreeChanges.FromIndexAsync(session, commit, cancellationToken) with { OldContents = [] }, cancellationToken);

    /// <summary>Checks that git can replace, delete and create the files of changes.</summary>
    /// <exception cref="FilesHeldException">git could not replace or delete some of them.</exception>
    /// <exception cref="NamesTooLongException">git could not create some of them.</exception>
    private static async Task EnsureWritableAsync(WriteSession session, IReadOnlyList<TreeChanges> changes, CancellationToken cancellationToken)
    {
        await HeldFiles.EnsureNoneAsync(session.Repository.WorkingTree!, changes.SelectMany(change => change.Files), cancellationToken);
        LongNames.EnsureNone(session.Repository.WorkingTree!, changes.SelectMany(change => change.Written).Select(file => file.Path));
    }

    /// <summary>Checks the files that merges change, also under the name that the current branch gave them since.</summary>
    /// <exception cref="FilesHeldException">git could not replace or delete some of them.</exception>
    /// <exception cref="NamesTooLongException">git could not create some of them.</exception>
    private static async Task EnsureWritableAsync(WriteSession session, IReadOnlyList<MergeStep> steps, CancellationToken cancellationToken)
    {
        await EnsureWritableAsync(session, [.. steps.Select(step => step.Changes)], cancellationToken);
        var files = steps.SelectMany(step => step.Changes.Files).ToHashSet(StringComparer.Ordinal);
        if (steps is [.., { From: { } oldest }] && (await TreeChanges.ToIndexAsync(session, oldest, cancellationToken)).Deleted.Any(files.Contains))
        {
            var renames = await TreeChanges.RenamesToIndexAsync(session, oldest, cancellationToken);
            var renamed = renames.Where(rename => files.Contains(rename.Key)).Select(rename => rename.Value).ToList();
            await HeldFiles.EnsureNoneAsync(session.Repository.WorkingTree!, renamed, cancellationToken);
            LongNames.EnsureNone(session.Repository.WorkingTree!, renamed);
        }
    }

    /// <summary>
    /// The abort of a rebase resets the working tree. With <c>rebase.autoStash</c> git does it before the rebase too, and
    /// brings the changes back after it.
    /// </summary>
    /// <exception cref="FilesHeldException">git could not replace some of the changed files.</exception>
    /// <exception cref="NamesTooLongException">git could not create some of the tracked files.</exception>
    private static async Task EnsureRebaseResetsAsync(WriteSession session, string? onto, bool isPull, CancellationToken cancellationToken)
    {
        LongNames.EnsureNone(session.Repository.WorkingTree!, await TrackedFilesAsync(session, cancellationToken));
        if (await AutoStash.IsSetAsync(session, "rebase", isPull, cancellationToken))
        {
            await EnsureResettableAsync(session, onto, cancellationToken);
            await EnsureNothingIsOnlyStagedAsync(session, cancellationToken);
        }
    }

    /// <summary>
    /// Checks that git can bring all files back to HEAD. When it cannot, their changes are in no stash. A tracked file that
    /// it cannot create is missing, so git tries to write it every time. The changes also have to come back as they were.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="other">The commit that is merged, or the new base, before the changes come back; null for none.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    private static async Task EnsureResettableAsync(WriteSession session, string? other, CancellationToken cancellationToken)
    {
        var changes = await TreeChanges.FromWorkingTreeAsync(session, "HEAD", cancellationToken);
        var changed = changes.Written.Select(file => file.Path).Concat(changes.Deleted).ToList();
        await HeldFiles.EnsureNoneAsync(session.Repository.WorkingTree!, changed, cancellationToken);
        LongNames.EnsureNone(session.Repository.WorkingTree!, changed.Concat(await TrackedFilesAsync(session, cancellationToken)));
        await RenamedInCase.EnsureNoneAsync(session, changes, untracked: [], cancellationToken);
        await BinaryAsText.EnsureNoneAsync(session, changed, commit: null, cancellationToken);
        if (other is not null && await ReturningChanges.AfterAsync(session, other, changes, cancellationToken) is { } returning)
        {
            await BinaryAsText.EnsureNoneComesBackAsync(session, changed, returning, cancellationToken);
        }

        session.Space.AddStashed(changed, andBack: true);
        changes = changes with { Commit = GitAttributes.SourceWithout(changed, changes.Commit) };
        await WrittenContents.PrepareForChangedAsync(session, changes, cancellationToken);
        await AlwaysChanged.EnsureNoneAsync(session, changes, byUser: false, cancellationToken);
        await FilteredAway.EnsureNoneAsync(session, changed, changes.Contents, byUser: false, cancellationToken);
    }

    /// <exception cref="FilesInTheWayException">Such files are staged, neither the folder nor HEAD has what is staged.</exception>
    private static async Task EnsureNoneIsOnlyCopyAsync(WriteSession session, Func<string, bool> isConcerned, InTheWay kind, InTheWay notShown, CancellationToken cancellationToken)
    {
        var staged = await TreeChanges.StagedAsync(session, cancellationToken);
        var gone = NotInFolder(session, NotInHead(staged).Where(content => isConcerned(content.Path)));
        var deleted = await DeletedOfAsync(session, gone, cancellationToken);
        if (deleted.Count > 0)
        {
            throw new FilesInTheWayException(deleted, kind);
        }

        if (gone.Count > 0)
        {
            throw new FilesInTheWayException([.. gone.Order(StringComparer.Ordinal)], notShown);
        }
    }

    /// <summary>What is staged and not only moved or copied from a changed or deleted file of HEAD.</summary>
    private static IEnumerable<WrittenContent> NotInHead(TreeChanges staged)
    {
        var before = staged.OldContents.Select(content => content.ObjectId).ToHashSet(StringComparer.Ordinal);
        return staged.Contents.Where(content => !before.Contains(content.ObjectId));
    }

    private static List<string> NotInFolder(WriteSession session, IEnumerable<WrittenContent> staged) =>
        [.. staged.Select(content => content.Path).Where(file => !UnseenFiles.IsFile(session.Repository.WorkingTree!, file))];

    /// <summary>Those of the files that git shows as deleted: not marked ones, and none outside of a sparse checkout, which nobody deleted.</summary>
    private static async Task<IReadOnlyList<string>> DeletedOfAsync(WriteSession session, List<string> gone, CancellationToken cancellationToken)
    {
        var deleted = new List<string>();
        foreach (var batch in PathBatches.Split(gone))
        {
            var result = await session.ReadAsync(["diff", "--name-only", "-z", "--no-renames", "--diff-filter=DT", "--", .. batch], cancellationToken);
            deleted.AddRange(Encoding.UTF8.GetString(result.StandardOutput.Span).Split('\0', StringSplitOptions.RemoveEmptyEntries).Intersect(batch, StringComparer.Ordinal));
        }

        return [.. deleted.Order(StringComparer.Ordinal)];
    }

    private static async Task<IReadOnlyList<string>> TrackedFilesAsync(WriteSession session, CancellationToken cancellationToken) =>
        Encoding.UTF8.GetString((await session.ReadAsync(["ls-files", "-z"], cancellationToken)).StandardOutput.Span)
            .Split('\0', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The tracked files with another content or mode than in the index.</summary>
    internal static async Task<IReadOnlyList<string>> FilesWithChangesAsync(WriteSession session, CancellationToken cancellationToken)
    {
        var result = await session.ReadAsync(["diff", "--numstat", "-z", "--no-renames", "--"], cancellationToken);
        var fields = Encoding.UTF8.GetString(result.StandardOutput.Span).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var files = new List<string>();
        for (var i = 0; i < fields.Length;)
        {
            files.Add(NumstatParser.ReadEntry(fields, ref i).Path);
        }

        return files;
    }

    /// <summary>The tracked files that differ from a commit, or from the index, also when only their time does.</summary>
    private static async Task<IReadOnlyList<string>> ChangedFilesAsync(WriteSession session, string? from, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> commit = from is null ? [] : [from];
        var result = await session.ReadAsync(["diff", "--name-only", "-z", "--no-renames", .. commit, "--"], cancellationToken);
        return Encoding.UTF8.GetString(result.StandardOutput.Span).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    private static bool IsAtOrBelow(string path, string directory) =>
        path == directory || (path.StartsWith(directory, StringComparison.Ordinal) && path[directory.Length] == '/');

    /// <summary>git refuses a merge while anything is staged, and when the merge changes a file with changes of the user.</summary>
    /// <param name="session">The write.</param>
    /// <param name="commit">The merged commit.</param>
    /// <param name="unseen">The files with changes that git does not see.</param>
    /// <param name="steps">What the merge changes.</param>
    /// <param name="moves">Which moved files count when git sees their changes.</param>
    /// <param name="mayHaveChanges">The user's settings may let git merge in spite of changes that it sees.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <returns>Whether there are, or may be, other changes that git sees.</returns>
    /// <exception cref="LocalChangesInTheWayException">There are such files.</exception>
    /// <exception cref="MarkedFilesChangedException">There are such files, and git does not see their changes.</exception>
    private static async Task<bool> EnsureNoLocalChangesInTheWayAsync(
        WriteSession session,
        string commit,
        UnseenFiles unseen,
        IReadOnlyList<MergeStep> steps,
        MovedFiles moves,
        bool mayHaveChanges,
        CancellationToken cancellationToken)
    {
        var hasChanges = mayHaveChanges;
        List<string> changed = [];
        if (!mayHaveChanges)
        {
            var staged = (await TreeChanges.ToIndexAsync(session, "HEAD", cancellationToken)).Files.ToList();
            if (staged.Count > 0)
            {
                throw new LocalChangesInTheWayException(staged, areStaged: true);
            }

            changed.AddRange(await FilesWithChangesAsync(session, cancellationToken));
            hasChanges = changed.Count > 0;
        }

        ThrowIfAnyHidden(await WrittenOfAsync(session, [.. unseen.Hidden], commit, steps, MovedFiles.Possible, cancellationToken));
        var touched = await WrittenOfAsync(session, changed, commit, steps, moves, cancellationToken);
        if (touched.Count > 0)
        {
            throw new LocalChangesInTheWayException([.. touched.Order(StringComparer.Ordinal)], areStaged: false);
        }

        return hasChanges;
    }

    /// <summary>Those of the files that git writes when it merges a commit. One that is the same on both sides already is not written.</summary>
    private static async Task<HashSet<string>> WrittenOfAsync(
        WriteSession session, List<string> files, string commit, IReadOnlyList<MergeStep> steps, MovedFiles moves, CancellationToken cancellationToken)
    {
        var touched = await TouchedAsync(session, files, steps, moves, cancellationToken);
        if (touched.Count > 0)
        {
            touched.IntersectWith((await TreeChanges.ToIndexAsync(session, commit, cancellationToken)).Files);
        }

        return touched;
    }

    /// <summary>The files with local changes that are still there, or have a directory in their place, which stops git too.</summary>
    private static async Task<List<string>> ChangedInFolderAsync(WriteSession session, CancellationToken cancellationToken)
    {
        var workingTree = session.Repository.WorkingTree!;
        var files = await FilesWithChangesAsync(session, cancellationToken);
        var replaced = files.Where(file => UnseenFiles.ObstacleOf(workingTree, file) == file).ToHashSet(StringComparer.Ordinal);
        foreach (var batch in PathBatches.Split([.. replaced]))
        {
            var entries = await session.ReadAsync(["ls-files", "--stage", "-z", "--", .. batch], cancellationToken);
            replaced.ExceptWith(SubmoduleService.ParseSubmodules(entries.StandardOutput.Span).Select(submodule => submodule.Path));
        }

        return [.. files.Where(file => replaced.Contains(file) || UnseenFiles.IsFile(workingTree, file))];
    }

    private static void ThrowIfAnyChanged(HashSet<string> files, bool reverted)
    {
        if (files.Count > 0)
        {
            throw new LocalChangesInTheWayException([.. files.Order(StringComparer.Ordinal)], areStaged: false, reverted ? "revert" : "cherry-pick");
        }
    }

    private static async Task<string> HeadAsync(WriteSession session, CancellationToken cancellationToken) =>
        Encoding.ASCII.GetString((await session.ReadAsync(["rev-parse", "--verify", "HEAD"], cancellationToken)).StandardOutput.Span).Trim();

    private static void ThrowIfAnyHidden(IEnumerable<string> paths)
    {
        if (paths.Order(StringComparer.Ordinal).ToList() is { Count: > 0 } hidden)
        {
            throw new MarkedFilesChangedException(hidden);
        }
    }

    private static void ThrowIfAny(IReadOnlyList<string> paths)
    {
        if (paths.Count > 0)
        {
            throw new FilesInTheWayException([.. paths.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]);
        }
    }

    private static IEnumerable<WrittenFile> WrittenBy(IEnumerable<MergeStep> steps) => steps.SelectMany(step => step.Changes.Written);

    internal static async Task<IReadOnlyList<string>> MergeBasesAsync(WriteSession session, string one, string other, CancellationToken cancellationToken)
    {
        var result = await session.ReadAsync(["merge-base", "--all", one, other], NoneExitCodes, cancellationToken);
        return Encoding.ASCII.GetString(result.StandardOutput.Span).Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    private static async Task<bool> ExistsAsync(WriteSession session, string revision, CancellationToken cancellationToken) =>
        await session.ResolveAsync(revision + "^{commit}", cancellationToken) is not null;

    private static async Task EnsureNoneAsync(WriteSession session, IEnumerable<WrittenFile> written, RenamedDirectories? renamed, CancellationToken cancellationToken)
    {
        var (untracked, trackedOtherwise) = await FindAllAsync(session, written, renamed, cancellationToken);
        ThrowIfAny(untracked);
        if (trackedOtherwise.Count > 0 && await StagedOfAsync(session, trackedOtherwise, cancellationToken) is { Count: > 0 } staged)
        {
            throw new FilesInTheWayException(staged, InTheWay.StagedInOtherCase);
        }
    }

    /// <summary>
    /// Checks a write that goes from HEAD to another commit. Where a file stands in place of a folder in one of HEAD, the
    /// index and the commit, git does not compare what is staged with HEAD, and drops it.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="index">What changes from the index to the commit.</param>
    /// <param name="changes">What changes from HEAD to the commit; the first when there is no HEAD.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">There are such staged files.</exception>
    private static async Task EnsureNoneStagedInPlaceAsync(WriteSession session, TreeChanges index, TreeChanges changes, CancellationToken cancellationToken)
    {
        var comparer = session.IgnoresCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var written = changes.Written.Select(file => file.Path).ToList();
        var paths = written.Concat(changes.Deleted).ToHashSet(comparer);
        var directories = written.SelectMany(RepositoryPath.DirectoriesOf).ToHashSet(comparer);
        var replaced = index.Deleted
            .Concat(index.Written.Select(file => file.Path).Except(index.Added, StringComparer.Ordinal))
            .Where(file => directories.Contains(file) || RepositoryPath.DirectoriesOf(file).Any(paths.Contains))
            .ToList();
        if (replaced.Count > 0 && await StagedOfAsync(session, replaced, cancellationToken) is { Count: > 0 } staged)
        {
            throw new FilesInTheWayException([.. staged.Order(StringComparer.Ordinal)], InTheWay.StagedInPlace);
        }
    }

    /// <summary>What git does not track and stands at one of the paths, sorted.</summary>
    private static async Task<IReadOnlyList<string>> FindAsync(WriteSession session, IEnumerable<WrittenFile> written, RenamedDirectories? renamed, CancellationToken cancellationToken) =>
        (await FindAllAsync(session, written, renamed, cancellationToken)).Untracked;

    /// <summary>
    /// What stands at one of the paths, sorted: what git does not track, and files of the index whose names differ from the
    /// path in letter case. With <c>core.ignoreCase</c> git replaces those without a look at what is staged.
    /// </summary>
    private static async Task<(IReadOnlyList<string> Untracked, IReadOnlyList<string> TrackedOtherwise)> FindAllAsync(
        WriteSession session, IEnumerable<WrittenFile> written, RenamedDirectories? renamed, CancellationToken cancellationToken)
    {
        var workingTree = session.Repository.WorkingTree!;
        var existing = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in written)
        {
            if (Find(workingTree, file.Path) is { } path
                && !(file.IsSubmodule && path == file.Path && FileType.Of(Path.Combine(workingTree, path)) == FileKind.Directory))
            {
                existing.Add(path);
            }
        }

        var candidates = renamed is null ? [] : await renamed.FindAsync(session, cancellationToken);
        if (existing.Count == 0 && candidates.Count == 0)
        {
            return ([], []);
        }

        var index = await session.ReadAsync(["ls-files", "-z"], cancellationToken);
        var names = Encoding.UTF8.GetString(index.StandardOutput.Span).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var tracked = names.ToHashSet(session.IgnoresCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var trackedOtherwise = session.IgnoresCase ? InOtherCase(names, existing) : [];
        existing.RemoveWhere(IsTracked);
        foreach (var candidate in candidates.Where(candidate => !existing.Contains(candidate.Path) && !IsTracked(candidate.Path)))
        {
            if (await renamed!.CanBeMovedAsync(session, candidate, cancellationToken))
            {
                existing.Add(candidate.Path);
            }
        }

        return ([.. existing.Order(StringComparer.Ordinal)], trackedOtherwise);

        bool IsTracked(string path) => FilesInTheWay.IsTracked(workingTree, path, tracked);
    }

    /// <summary>The names that are one of the paths, or in one of them, but only when letter case is ignored.</summary>
    private static List<string> InOtherCase(string[] names, HashSet<string> paths)
    {
        var others = paths.Except(names, StringComparer.Ordinal).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return others.Count == 0
            ? []
            : [.. names.Where(name => RepositoryPath.DirectoriesOf(name).Append(name).Any(path => others.Contains(path) && !paths.Contains(path))).Order(StringComparer.Ordinal)];
    }

    /// <summary>Those of the files that the index has in another state than HEAD.</summary>
    private static async Task<IReadOnlyList<string>> StagedOfAsync(WriteSession session, IReadOnlyList<string> files, CancellationToken cancellationToken) =>
        await ExistsAsync(session, "HEAD", cancellationToken)
            ? [.. files.Intersect((await TreeChanges.ToIndexAsync(session, "HEAD", cancellationToken)).Files, StringComparer.Ordinal)]
            : files;

    /// <summary>
    /// Whether what stands at a path is tracked, for a directory all its files. Those of a submodule are not, although
    /// its path is.
    /// </summary>
    public static bool IsTracked(string workingTree, string path, HashSet<string> tracked) =>
        FileType.Of(Path.Combine(workingTree, path)) == FileKind.Directory
            ? IsDirectoryOfTrackedFiles(workingTree, path, tracked)
            : tracked.Contains(path);

    private static bool IsDirectoryOfTrackedFiles(string workingTree, string path, HashSet<string> tracked)
    {
        var location = Path.Combine(workingTree, path);
        try
        {
            return FileType.Of(location) == FileKind.Directory && FilesIn(new DirectoryInfo(location), path).All(tracked.Contains);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static IEnumerable<string> FilesIn(DirectoryInfo directory, string path) =>
        directory.EnumerateFileSystemInfos().SelectMany(entry => entry is DirectoryInfo { LinkTarget: null } child
            ? FilesIn(child, $"{path}/{entry.Name}")
            : [$"{path}/{entry.Name}"]);

    /// <summary>Which files count as moved by a merge.</summary>
    private enum MovedFiles
    {
        /// <summary>Those that git finds to be renamed.</summary>
        Detected,

        /// <summary>Those, and all that some git, with some settings, may take for files of a renamed directory.</summary>
        DetectedOrInFolder,

        /// <summary>All that some git, with some settings, may take for renamed or in a renamed directory.</summary>
        Possible,

        /// <summary>Like <see cref="Possible"/>, when the merge may start from something else than what is there now.</summary>
        PossibleLater,
    }

    /// <summary>What the user's settings make of a merge.</summary>
    /// <param name="PreventFastForward">git makes a merge commit also where it could move the branch forward.</param>
    /// <param name="HasOwnOptions">A strategy or options of the branch are set, which may refuse or change more than a usual merge.</param>
    /// <param name="IsOlder">The strategy is that of older git, which can replace files with local changes.</param>
    private sealed record MergeSettings(bool PreventFastForward, bool HasOwnOptions, bool IsOlder)
    {
        /// <summary>The moved files whose changes git could replace. Newer git refuses itself what is not certain.</summary>
        public MovedFiles ChangesReplaced => IsOlder ? MovedFiles.Possible : MovedFiles.Detected;

        private static readonly IReadOnlyList<string> OlderStrategies = ["recursive", "subtree"];

        public static async Task<MergeSettings> ReadAsync(WriteSession session, FastForward fastForward, CancellationToken cancellationToken)
        {
            var entries = await session.ReadConfigAsync(cancellationToken);
            var own = entries.Where(entry =>
                entry.Key is "pull.twohead" || (entry.Key.StartsWith("branch.", StringComparison.Ordinal) && entry.Key.EndsWith(".mergeoptions", StringComparison.Ordinal))).ToList();
            var makesCommit = fastForward switch
            {
                FastForward.AsConfigured => entries.Any(entry => entry.Key == "merge.ff" && entry.Value != "only" && !RepositoryConfig.IsTrue(entry.Value)),
                _ => fastForward == FastForward.Never,
            };
            var isOlder = !session.Repository.Capabilities.MergeKeepsLocalChanges
                || own.Exists(entry => OlderStrategies.Any(strategy => entry.Value?.Contains(strategy, StringComparison.Ordinal) == true));
            return new MergeSettings(own.Count > 0 || makesCommit, own.Count > 0, isOlder);
        }
    }
}

/// <summary>What a file is that a write would replace.</summary>
public enum InTheWay
{
    /// <summary>git does not track it.</summary>
    NotTracked,

    /// <summary>It is staged, and the disk does not tell its name apart from that of a file that comes.</summary>
    StagedInOtherCase,

    /// <summary>It is staged, and a folder is in place of a file there, or the other way round.</summary>
    StagedInPlace,

    /// <summary>It was changed or deleted after it was staged, and what is staged would go.</summary>
    OnlyStaged,

    /// <summary>It was deleted after it was staged, and what is staged would go.</summary>
    DeletedSinceStaged,

    /// <summary>It is staged and not in the folder, which git does not show: the file is marked, or outside of a sparse checkout.</summary>
    StagedAndNotShown,

    /// <summary>It is staged and not in the folder, which git does not show, because the user marked the file.</summary>
    StagedAndMarked,
}

/// <summary>git could overwrite or delete files whose contents are in no commit; nothing was done.</summary>
public sealed class FilesInTheWayException(IReadOnlyList<string> paths, InTheWay kind = InTheWay.NotTracked)
    : Exception("Nothing was done: " + kind switch
    {
        InTheWay.StagedInOtherCase =>
            $"git could overwrite {Name(paths)} with a file whose name differs only in upper and lower case, which this disk does not tell apart. What you staged there is in no commit. Commit it first, or rename {(paths.Count == 1 ? "the file" : "the files")}.",
        InTheWay.StagedInPlace =>
            $"git would drop {Name(paths)}, because a folder is in place of a file there, or the other way round. What you staged is in no commit. Commit or stash it first.",
        InTheWay.OnlyStaged =>
            $"{Name(paths)} changed after {(paths.Count == 1 ? "it was" : "they were")} staged, and git would drop what is staged. It is in no commit. Commit or stash it first.",
        InTheWay.DeletedSinceStaged =>
            $"{Name(paths)} {(paths.Count == 1 ? "was" : "were")} deleted after {(paths.Count == 1 ? "it was" : "they were")} staged, and this would drop what is staged too. To get {(paths.Count == 1 ? "the file" : "the files")} back, discard the deletion in the list of unstaged changes. To give {(paths.Count == 1 ? "it" : "them")} up, stage the deletion.",
        InTheWay.StagedAndNotShown =>
            $"{Name(paths)} {(paths.Count == 1 ? "is" : "are")} staged, but not in the folder, and this would drop what is staged. It is in no commit. Commit it first. git does not show the missing {(paths.Count == 1 ? "file" : "files")} because of a sparse checkout or a mark of git update-index.",
        InTheWay.StagedAndMarked =>
            $"{Name(paths)} {(paths.Count == 1 ? "is" : "are")} staged, but not in the folder, and this would drop what is staged. git does not show that because of a mark of git update-index. Remove the mark with --no-assume-unchanged or --no-skip-worktree. git shows the {(paths.Count == 1 ? "file" : "files")} as deleted then: discard the deletion to get {(paths.Count == 1 ? "it" : "them")} back, or stage it to give {(paths.Count == 1 ? "it" : "them")} up.",
        _ => $"git could overwrite {Name(paths)}, which {(paths.Count == 1 ? "is" : "are")} in no commit. Move, rename or delete {(paths.Count == 1 ? "it" : "them")} first.",
    })
{
    private const int NamedPaths = 5;

    public IReadOnlyList<string> Paths => paths;

    public InTheWay Kind => kind;

    /// <summary>The first paths in quotation marks and the number of the others.</summary>
    internal static string Name(IReadOnlyList<string> paths)
    {
        var names = string.Join(", ", paths.Take(NamedPaths).Select(path => $"'{path}'"));
        return paths.Count > NamedPaths ? $"{names} and {paths.Count - NamedPaths} more" : names;
    }
}

/// <summary>
/// git could throw away changes that it does not see, because the user marked the files with <c>git update-index</c>
/// <c>--assume-unchanged</c> or <c>--skip-worktree</c>; nothing was done.
/// </summary>
public sealed class MarkedFilesChangedException(IReadOnlyList<string> paths)
    : Exception($"Nothing was done: git was told not to look at changes of {FilesInTheWayException.Name(paths)} (git update-index --assume-unchanged or --skip-worktree) and could throw them away. Save them elsewhere, or remove the mark with --no-assume-unchanged or --no-skip-worktree.")
{
    public IReadOnlyList<string> Paths => paths;
}

/// <summary>
/// git gave up a merge and reset files with changes that it does not see, and they could not be put back. They are objects
/// of the repository now.
/// </summary>
/// <param name="copies">Which files they are, and how to get their content.</param>
/// <param name="inner">Why git gave up the merge.</param>
public sealed class MarkedFilesResetException(string copies, Exception inner)
    : Exception($"git gave up the merge and reset files that it was told not to look at (git update-index --assume-unchanged):\n{copies}\n\n{inner.Message}", inner);

/// <summary>A merge or stash would change files with changes that are in no commit, or anything is staged before a merge; nothing was done.</summary>
public sealed class LocalChangesInTheWayException(IReadOnlyList<string> paths, bool areStaged, string changedBy = "merge")
    : Exception(areStaged
        ? $"Nothing was done: git merges only when nothing is staged. Commit, stash or unstage {FilesInTheWayException.Name(paths)} first."
        : $"Nothing was done: the {changedBy} changes {FilesInTheWayException.Name(paths)}, which {(paths.Count == 1 ? "has" : "have")} changes that are in no commit. Commit or stash them first.")
{
    public IReadOnlyList<string> Paths => paths;
}
