using System.Text;
using Burl.Core.Content;
using Burl.Core.Parsing;
using Burl.Core.Repositories;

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
    private static readonly IReadOnlySet<int> VerifyExitCodes = new HashSet<int> { 0, 1, 128 };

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
        var displaced = unseen.Displaced;
        if (displaced.Count > 0 && onlyDifferences)
        {
            var changes = await TreeChanges.ToIndexAsync(session, commit, cancellationToken);
            var differing = changes.Written.Select(file => file.Path).Concat(changes.Deleted).ToHashSet(StringComparer.Ordinal);
            displaced = [.. displaced.Where(file => differing.Contains(file.File))];
        }

        ThrowIfAny([.. others, .. displaced.Select(file => file.Obstacle)]);
        return [.. found, .. unseen.Marked, .. unseen.Skipped];
    }

    /// <summary>Checks a switch to a commit, which leaves alone what HEAD and the commit have in common, so also a file whose removal is staged.</summary>
    /// <param name="session">The write.</param>
    /// <param name="commit">The commit.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">Files that git does not track are in the way.</exception>
    public static async Task EnsureNoneForCheckoutAsync(WriteSession session, string commit, CancellationToken cancellationToken)
    {
        var files = await TreeChanges.NotInIndexAsync(session, commit, cancellationToken);
        if (await ExistsAsync(session, "HEAD", cancellationToken))
        {
            var written = (await TreeChanges.BetweenAsync(session, "HEAD", commit, cancellationToken)).Written;
            files.IntersectWith(written);
            await EnsureNoneDisplacedAsync(session, written, cancellationToken);
        }

        await EnsureNoneAsync(session, files, renamed: null, cancellationToken);
    }

    /// <summary>
    /// Checks a merge or fast-forward: a file that only the current branch removed stays removed. Whatever makes git refuse
    /// a real merge, it then resets the working tree and brings back only what a stash has.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="commit">Full id of the merged commit.</param>
    /// <param name="onlyFastForward">git is told to refuse anything but a fast-forward, which it does before it changes files.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">Files that git does not track are in the way.</exception>
    /// <exception cref="MarkedFilesChangedException">git could refuse the merge and then reset files whose changes it does not see.</exception>
    public static async Task EnsureNoneForMergeAsync(WriteSession session, string commit, bool onlyFastForward, CancellationToken cancellationToken)
    {
        var files = await TreeChanges.NotInIndexAsync(session, commit, cancellationToken);
        if (!await ExistsAsync(session, "HEAD", cancellationToken))
        {
            await EnsureNoneAsync(session, files, renamed: null, cancellationToken);
            return;
        }

        var bases = await MergeBasesAsync(session, "HEAD", commit, cancellationToken);
        var isAhead = bases is [var only] && only == await HeadAsync(session, cancellationToken);
        if (bases.Contains(commit) || (onlyFastForward && !isAhead))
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
        var settings = await MergeSettings.ReadAsync(session, cancellationToken);
        if (isAhead && !settings.PreventFastForward)
        {
            await EnsureNoneDisplacedAsync(session, steps[0].Changes.Written, cancellationToken);
            return;
        }

        var unseen = await UnseenFiles.ReadAsync(session, withHead: true, cancellationToken);
        ThrowIfAny([.. unseen.Displaced.Select(file => file.Obstacle)]);
        if (unseen.Marked.Count > 0 && (settings.HasOwnOptions || await CanBeRefusedAsync(session, unseen.Marked, steps, cancellationToken)))
        {
            throw new MarkedFilesChangedException(unseen.Marked);
        }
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

        ThrowIfAny([.. displaced.Select(file => file.Obstacle)]);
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
    /// <exception cref="FilesInTheWayException">A directory is in place of a file, or something else in place of its directory.</exception>
    public static void EnsureNoneForSide(WriteSession session, IReadOnlyList<string> paths)
    {
        var workingTree = session.Repository.WorkingTree!;
        ThrowIfAny([.. paths.Select(path => UnseenFiles.ObstacleOf(workingTree, path)).OfType<string>()]);
    }

    /// <summary>Checks a stash, whose changes are merged into the working tree.</summary>
    /// <param name="session">The write.</param>
    /// <param name="stash">The commit of the stash.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">Files that git does not track are in the way.</exception>
    public static async Task EnsureNoneForStashAsync(WriteSession session, string stash, CancellationToken cancellationToken)
    {
        var before = stash + "^1";
        var step = new MergeStep(before, stash, await TreeChanges.BetweenAsync(session, before, stash, cancellationToken));
        await EnsureNoneAsync(session, step.Changes.Written, new RenamedDirectories("HEAD", [step]), cancellationToken);
        await EnsureNoneDisplacedAsync(session, [step], cancellationToken);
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
            await EnsureNoneDisplacedAsync(session, steps, cancellationToken);
        }
    }

    /// <summary>Checks a rebase of the current branch. With <c>rebase.autoStash</c> git resets the working tree even when there is nothing to rebase.</summary>
    /// <param name="session">The write.</param>
    /// <param name="onto">Full id of the new base.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">Files that git does not track are in the way.</exception>
    public static async Task EnsureNoneForRebaseAsync(WriteSession session, string onto, CancellationToken cancellationToken)
    {
        if (!await ExistsAsync(session, "HEAD", cancellationToken))
        {
            await EnsureNoneAsync(session, await TreeChanges.NotInIndexAsync(session, onto, cancellationToken), renamed: null, cancellationToken);
            return;
        }

        if (await MergeBasesAsync(session, onto, "HEAD", cancellationToken) is [var common] && common == onto
            && (await session.ReadAsync(["rev-list", "--merges", "--max-count=1", $"{onto}..HEAD", "--"], cancellationToken)).StandardOutput.IsEmpty)
        {
            // The branch is there already, so git rebases nothing.
            await EnsureNoneDisplacedAsync(session, cancellationToken);
            return;
        }

        await EnsureNoneForHistoryEditAsync(session, onto, "HEAD", cancellationToken);
    }

    /// <summary>
    /// Checks a rebase that git does in any case: it checks out the base and then applies the commits one by one, so a
    /// file that one of them adds and a later one removes is written too.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="onto">The base; null for a rebase of all commits.</param>
    /// <param name="tip">The last commit that is applied.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">Files that git does not track are in the way.</exception>
    public static async Task EnsureNoneForHistoryEditAsync(WriteSession session, string? onto, string tip, CancellationToken cancellationToken)
    {
        var steps = await TreeChanges.OfRangeAsync(session, onto is null ? tip : $"{onto}..{tip}", cancellationToken);
        var files = WrittenBy(steps).ToHashSet();
        if (onto is not null)
        {
            files.UnionWith(await TreeChanges.NotInIndexAsync(session, onto, cancellationToken));
        }

        await EnsureNoneAsync(session, files, new RenamedDirectories(onto, steps), cancellationToken);
        await EnsureNoneDisplacedAsync(session, cancellationToken);
    }

    /// <summary>Checks the rest of a rebase in progress, whose base is checked out already.</summary>
    /// <param name="session">The write.</param>
    /// <param name="onto">The base.</param>
    /// <param name="tip">The last commit that is applied.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">Files that git does not track are in the way.</exception>
    public static async Task EnsureNoneForRestOfRebaseAsync(WriteSession session, string onto, string tip, CancellationToken cancellationToken)
    {
        var steps = await TreeChanges.OfRangeAsync(session, $"{onto}..{tip}", cancellationToken);
        await EnsureNoneAsync(session, WrittenBy(steps), new RenamedDirectories("HEAD", steps), cancellationToken);
        await EnsureNoneDisplacedAsync(session, steps, cancellationToken);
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

    /// <summary>Checks for things in place of the tracked files that merges may write.</summary>
    private static async Task EnsureNoneDisplacedAsync(WriteSession session, IReadOnlyList<MergeStep> steps, CancellationToken cancellationToken)
    {
        var displaced = (await UnseenFiles.ReadAsync(session, withHead: false, cancellationToken)).Displaced;
        var touched = await TouchedAsync(session, [.. displaced.Select(file => file.File)], steps, cancellationToken);
        ThrowIfAny([.. displaced.Where(file => touched.Contains(file.File)).Select(file => file.Obstacle)]);
    }

    /// <summary>
    /// The files that one of the merges may write or delete: those it changes, and those that got their name after the
    /// merge's base when a file or directory was renamed on any side.
    /// </summary>
    private static async Task<HashSet<string>> TouchedAsync(WriteSession session, List<string> files, IReadOnlyList<MergeStep> steps, CancellationToken cancellationToken)
    {
        var touched = new HashSet<string>(StringComparer.Ordinal);
        if (files.Count == 0)
        {
            return touched;
        }

        foreach (var step in steps)
        {
            touched.UnionWith(step.Changes.Written.Select(file => file.Path).Concat(step.Changes.Deleted).Intersect(files, StringComparer.Ordinal));
            if (step.From is not null && await TreeChanges.ToIndexAsync(session, step.From, cancellationToken) is var current
                && (current.Deleted.Count > 0 || step.Changes.Deleted.Count > 0))
            {
                touched.UnionWith(current.Added.Intersect(files, StringComparer.Ordinal));
            }
        }

        return touched;
    }

    private static bool IsAtOrBelow(string path, string directory) =>
        path == directory || (path.StartsWith(directory, StringComparison.Ordinal) && path[directory.Length] == '/');

    /// <summary>Whether git may refuse a merge: anything is staged, or the merge writes a file with changes, marked ones included.</summary>
    private static async Task<bool> CanBeRefusedAsync(WriteSession session, IReadOnlyList<string> marked, IReadOnlyList<MergeStep> steps, CancellationToken cancellationToken)
    {
        if ((await session.ReadAsync(["diff", "--cached", "--quiet", "HEAD", "--"], NoneExitCodes, cancellationToken)).ExitCode != 0)
        {
            return true;
        }

        var changed = await session.ReadAsync(["diff", "--numstat", "-z", "--no-renames", "--"], cancellationToken);
        var fields = Encoding.UTF8.GetString(changed.StandardOutput.Span).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var files = marked.ToList();
        for (var i = 0; i < fields.Length;)
        {
            files.Add(NumstatParser.ReadEntry(fields, ref i).Path);
        }

        return (await TouchedAsync(session, files, steps, cancellationToken)).Count > 0;
    }

    private static async Task<string> HeadAsync(WriteSession session, CancellationToken cancellationToken) =>
        Encoding.ASCII.GetString((await session.ReadAsync(["rev-parse", "--verify", "HEAD"], cancellationToken)).StandardOutput.Span).Trim();

    private static void ThrowIfAny(IReadOnlyList<string> paths)
    {
        if (paths.Count > 0)
        {
            throw new FilesInTheWayException([.. paths.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]);
        }
    }

    private static IEnumerable<WrittenFile> WrittenBy(IEnumerable<MergeStep> steps) => steps.SelectMany(step => step.Changes.Written);

    private static async Task<IReadOnlyList<string>> MergeBasesAsync(WriteSession session, string one, string other, CancellationToken cancellationToken)
    {
        var result = await session.ReadAsync(["merge-base", "--all", one, other], NoneExitCodes, cancellationToken);
        return Encoding.ASCII.GetString(result.StandardOutput.Span).Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    private static async Task<bool> ExistsAsync(WriteSession session, string revision, CancellationToken cancellationToken) =>
        (await session.ReadAsync(["rev-parse", "--verify", "--quiet", revision + "^{commit}"], VerifyExitCodes, cancellationToken)).ExitCode == 0;

    private static async Task EnsureNoneAsync(WriteSession session, IEnumerable<WrittenFile> written, RenamedDirectories? renamed, CancellationToken cancellationToken) =>
        ThrowIfAny(await FindAsync(session, written, renamed, cancellationToken));

    /// <summary>What git does not track and stands at one of the paths, sorted.</summary>
    private static async Task<IReadOnlyList<string>> FindAsync(WriteSession session, IEnumerable<WrittenFile> written, RenamedDirectories? renamed, CancellationToken cancellationToken)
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
            return [];
        }

        var ignoreCase = await session.ReadAsync(["config", "--get", "core.ignorecase"], NoneExitCodes, cancellationToken);
        var isCaseIgnored = ignoreCase.ExitCode == 0 && RepositoryConfig.IsTrue(Encoding.UTF8.GetString(ignoreCase.StandardOutput.Span).Trim());
        var index = await session.ReadAsync(["ls-files", "-z"], cancellationToken);
        var tracked = Encoding.UTF8.GetString(index.StandardOutput.Span).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(isCaseIgnored ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        existing.RemoveWhere(IsTracked);
        foreach (var candidate in candidates.Where(candidate => !existing.Contains(candidate.Path) && !IsTracked(candidate.Path)))
        {
            if (await renamed!.CanBeMovedAsync(session, candidate, cancellationToken))
            {
                existing.Add(candidate.Path);
            }
        }

        return [.. existing.Order(StringComparer.Ordinal)];

        bool IsTracked(string path) => tracked.Contains(path) || IsDirectoryOfTrackedFiles(workingTree, path, tracked);
    }

    /// <summary>Whether all files of a directory are tracked.</summary>
    public static bool IsDirectoryOfTrackedFiles(string workingTree, string path, HashSet<string> tracked)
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

    /// <summary>What the user's settings make of a merge.</summary>
    /// <param name="PreventFastForward">git makes a merge commit or an automatic stash also where it could move the branch forward.</param>
    /// <param name="HasOwnOptions">A strategy or options of the branch are set, which may refuse or change more than a usual merge.</param>
    private sealed record MergeSettings(bool PreventFastForward, bool HasOwnOptions)
    {
        public static async Task<MergeSettings> ReadAsync(WriteSession session, CancellationToken cancellationToken)
        {
            var result = await session.ReadAsync(["config", "--list", "--show-scope", "--show-origin", "-z"], cancellationToken);
            var entries = ConfigListParser.Parse(result.StandardOutput.Span);
            var hasOwnOptions = entries.Any(entry =>
                entry.Key is "pull.twohead" || (entry.Key.StartsWith("branch.", StringComparison.Ordinal) && entry.Key.EndsWith(".mergeoptions", StringComparison.Ordinal)));
            var makesCommit = entries.Any(entry => entry.Key is "merge.ff" or "pull.ff" && entry.Value is not null && !entry.Value.Equals("only", StringComparison.OrdinalIgnoreCase) && !RepositoryConfig.IsTrue(entry.Value));
            var stashes = entries.LastOrDefault(entry => entry.Key == "merge.autostash") is { } autoStash && RepositoryConfig.IsTrue(autoStash.Value);
            return new MergeSettings(hasOwnOptions || makesCommit || stashes, hasOwnOptions);
        }
    }
}

/// <summary>git could overwrite or delete files that it does not track; nothing was done.</summary>
public sealed class FilesInTheWayException(IReadOnlyList<string> paths)
    : Exception($"Nothing was done: git could overwrite {Name(paths)}, which {(paths.Count == 1 ? "is" : "are")} in no commit. Move, rename or delete {(paths.Count == 1 ? "it" : "them")} first.")
{
    private const int NamedPaths = 5;

    public IReadOnlyList<string> Paths => paths;

    /// <summary>The first paths in quotation marks and the number of the others.</summary>
    internal static string Name(IReadOnlyList<string> paths)
    {
        var names = string.Join(", ", paths.Take(NamedPaths).Select(path => $"'{path}'"));
        return paths.Count > NamedPaths ? $"{names} and {paths.Count - NamedPaths} more" : names;
    }
}

/// <summary>
/// git could throw away changes that it does not see, because the user marked the files with
/// <c>git update-index --assume-unchanged</c>; nothing was done.
/// </summary>
public sealed class MarkedFilesChangedException(IReadOnlyList<string> paths)
    : Exception($"Nothing was done: git was told to take {FilesInTheWayException.Name(paths)} for unchanged (git update-index --assume-unchanged) and could throw the changes away. Save them elsewhere, or remove the mark with git update-index --no-assume-unchanged.")
{
    public IReadOnlyList<string> Paths => paths;
}
