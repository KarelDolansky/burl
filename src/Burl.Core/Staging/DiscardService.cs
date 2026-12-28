using System.Text;
using Burl.Core.Content;
using Burl.Core.Git;
using Burl.Core.Models;
using Burl.Core.Parsing;
using Burl.Core.Repositories;
using Burl.Core.Storage;
using Burl.Core.Writing;

namespace Burl.Core.Staging;

/// <summary>The outcome of a discard.</summary>
/// <param name="BackupId">Id of the copies that undo the discard; <c>null</c> when nothing was copied.</param>
/// <param name="Paths">The files that were set back or deleted.</param>
/// <param name="StillChanged">
/// Those that git takes for changed all the same, because the repository does not have them in the form that
/// <c>.gitattributes</c> asks for; a commit ends that.
/// </param>
public sealed record DiscardResult(string? BackupId, IReadOnlyList<string> Paths, IReadOnlyList<string> StillChanged);

/// <summary>The files were discarded or replaced, but the repository's <c>post-checkout</c> hook failed.</summary>
public sealed class DiscardHookFailedException(DiscardResult result, CheckoutHookFailedException failure)
    : CheckoutHookFailedException(failure.Output, failure)
{
    public DiscardResult Result => result;
}

/// <summary>What Burl was doing when it or the computer stopped.</summary>
public enum InterruptedStep
{
    /// <summary>It took the files away, or it could not record that it was done.</summary>
    Discard,

    /// <summary>It put the files back.</summary>
    Undo,
}

/// <summary>A discard that can be undone.</summary>
/// <param name="BackupId">Id of the copies that undo it.</param>
/// <param name="Created">When it happened.</param>
/// <param name="Paths">The files that were set back or deleted.</param>
/// <param name="Cause">What took them away.</param>
/// <param name="Interrupted">
/// The step that did not run to its end; null when all did. <paramref name="Paths"/> are then the files that are not as
/// they were before the discard.
/// </param>
public sealed record UndoableDiscard(string BackupId, DateTimeOffset Created, IReadOnlyList<string> Paths, DiscardCause Cause, InterruptedStep? Interrupted);

/// <summary>
/// Discards unstaged changes: tracked files go back to their index version, untracked files and those only marked for
/// adding are deleted. Ignored files, staged changes and submodules stay. The files are copied to a backup first, so
/// the discard can be undone.
/// </summary>
public static class DiscardService
{
    /// <param name="writer">Runs the write.</param>
    /// <param name="backups">Keeps the copies.</param>
    /// <param name="repository">A repository with a working tree.</param>
    /// <param name="paths">Repository-relative files or directories (a trailing <c>/</c> names a directory).</param>
    /// <param name="withoutBackup">Discard without a copy (the user agreed after <see cref="DiscardBackupTooLargeException"/>).</param>
    /// <param name="cancellationToken">Cancels the discard until it starts.</param>
    /// <exception cref="InvalidRepositoryPathException">A path is not allowed.</exception>
    /// <exception cref="ArgumentException">A path is in conflict, holds another repository, or its old version would replace a file that is not discarded.</exception>
    /// <exception cref="DiscardBackupTooLargeException">The files are too large to copy.</exception>
    /// <exception cref="DiscardFilesChangedException">Another program wrote files meanwhile; these stay as they are now.</exception>
    /// <exception cref="DiscardHookFailedException">The files were discarded, but the repository's hook failed.</exception>
    /// <exception cref="GitRefusedException">git could not write a file; what was discarded until then can be undone.</exception>
    public static Task<DiscardResult> DiscardAsync(
        RepositoryWriter writer,
        DiscardBackupStore backups,
        RepositoryContext repository,
        IReadOnlyList<string> paths,
        bool withoutBackup,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(backups);
        StagingService.EnsureWorkingTree(repository);
        var validated = StagingService.ValidatePaths(paths);
        return writer.RunAsync(repository, (session, token) => DiscardAsync(session, backups, validated, withoutBackup, token), cancellationToken);
    }

    /// <summary>The discards of the working tree whose copies are still kept, newest first.</summary>
    /// <param name="writer">Knows whether a discard or undo is running, which is not complete either.</param>
    /// <param name="backups">Keeps the copies.</param>
    /// <param name="repository">The repository; one without a working tree or on a server has none.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static async Task<IReadOnlyList<UndoableDiscard>> ListAsync(
        RepositoryWriter writer,
        DiscardBackupStore backups,
        RepositoryContext repository,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(backups);
        ArgumentNullException.ThrowIfNull(repository);
        var discards = new List<UndoableDiscard>();
        if (repository.IsRemote || repository.WorkingTree is not { } workingTree)
        {
            return discards;
        }

        foreach (var backup in await backups.ListAsync(workingTree, cancellationToken))
        {
            if (InterruptedStepOf(backup) is null)
            {
                discards.Add(Describe(backup, backup.Files, interrupted: null));
            }
            else if (!writer.IsChangingFiles(repository) && await ReadAgainAsync(backup) is { } ended)
            {
                var interrupted = InterruptedStepOf(ended);
                var files = interrupted is null ? ended.Files : [.. ended.Files.Where(file => !IsAsBefore(backups, ended, file, workingTree))];
                if (files.Count > 0)
                {
                    discards.Add(Describe(ended, files, interrupted));
                }
            }
        }

        return discards;

        InterruptedStep? InterruptedStepOf(DiscardBackup backup) =>
            !backup.Complete ? InterruptedStep.Discard
            : ReturningFiles.AreLeft(backup, workingTree) ? InterruptedStep.Undo
            : null;

        static UndoableDiscard Describe(DiscardBackup backup, IReadOnlyList<DiscardedFile> files, InterruptedStep? interrupted) =>
            new(backup.Id, backup.Created, [.. files.Select(file => file.Path)], backup.Cause, interrupted);

        // The discard or undo may have ended after the first read.
        async Task<DiscardBackup?> ReadAgainAsync(DiscardBackup backup)
        {
            try
            {
                return await backups.ReadAsync(backup.Id, cancellationToken);
            }
            catch (DiscardBackupNotFoundException)
            {
                return null;
            }
        }
    }

    /// <summary>A file that cannot be read now may have changed.</summary>
    private static bool IsAsBefore(DiscardBackupStore backups, DiscardBackup backup, DiscardedFile file, string workingTree)
    {
        try
        {
            return WorkingTreeFile.IsInItsDirectory(workingTree, file.Path)
                ? backups.IsAsBefore(backup, file, RepositoryPath.ResolveInWorkingTree(workingTree, file.Path))
                : file is { Backup: null, LinkTarget: null };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidRepositoryPathException)
        {
            return false;
        }
    }

    /// <summary>
    /// Puts the files of a discard back, if none of them has other content now. A file that is missing or already back
    /// is no obstacle, so an undo that failed at a file another program holds can be repeated. All files are written
    /// into a directory of their own first, so nothing is changed when one of them cannot be written. Nobody knows what an
    /// interrupted discard left in a file, so it is replaced only when git has its content.
    /// </summary>
    /// <exception cref="DiscardBackupNotFoundException">The backup is unknown, expired, undone or of another repository.</exception>
    /// <exception cref="DiscardUndoConflictException">A file changed after the discard; nothing is put back.</exception>
    /// <exception cref="DiskFullException">The files do not fit on the disk.</exception>
    public static Task UndoAsync(
        RepositoryWriter writer,
        DiscardBackupStore backups,
        RepositoryContext repository,
        string backupId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(backups);
        StagingService.EnsureWorkingTree(repository);
        return writer.RunAsync(
            repository,
            async (session, token) =>
            {
                var backup = await backups.ReadAsync(backupId, token);
                var workingTree = session.Repository.WorkingTree!;
                if (!DiscardBackupStore.BelongsTo(backup, workingTree))
                {
                    throw new DiscardBackupNotFoundException(backupId);
                }

                var paths = backup.Files.Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
                var present = backup.Files.Where(file => WorkingTreeFile.IsInItsDirectory(workingTree, file.Path))
                    .Select(file => (File: file, Location: RepositoryPath.ResolveInWorkingTree(workingTree, file.Path)))
                    .ToList();
                var returning = backup.Files.Where(file => file.Backup is not null || file.LinkTarget is not null).ToList();
                var stamps = present.ToDictionary(f => f.File.Path, f => FileStamp.Of(f.Location), StringComparer.Ordinal);
                var states = present.ToDictionary(f => f.File.Path, f => DiscardBackupStore.StateOf(f.Location), StringComparer.Ordinal);
                var stored = await StoredInGitAsync(
                    session,
                    [.. present.Where(f => f.File.After is null && FileType.Of(f.Location) == FileKind.Regular && !IsBack(f.File)).Select(f => f.File.Path)],
                    token);
                bool IsBack(DiscardedFile file) => states.TryGetValue(file.Path, out var state) && state != file.After && state == backups.OriginalStateOf(backup, file);

                bool IsAsLeft(DiscardedFile file) => file.After is { } after ? states[file.Path] == after : stored.Contains(file.Path);

                var changed = present.Where(f => !IsAsLeft(f.File) && states[f.File.Path] != DiscardBackupStore.Missing && !IsBack(f.File)).Select(f => f.File.Path)
                    .Concat(returning.SelectMany(file => InTheWayOf(workingTree, file.Path)).Where(path => !paths.Contains(path)))
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                if (changed.Count > 0)
                {
                    throw new DiscardUndoConflictException(changed);
                }

                var missing = returning.Where(file => !IsBack(file)).ToList();
                var replaced = present.Where(f => !IsBack(f.File) && FileType.Of(f.Location) is not (FileKind.Missing or FileKind.Directory)).ToList();
                await HeldFiles.EnsureNoneAsync(workingTree, replaced.Select(f => f.File).Concat(missing).Select(file => file.Path), token);
                session.Space.AddCopies(missing.Where(file => file.Backup is not null).Select(file => backups.CopyOf(backup, file)));
                session.Space.EnsureEnough();

                using var files = new ReturningFiles(backups, backup, workingTree);
                await files.PrepareAsync(missing, token);
                bool IsWritten((DiscardedFile File, string Location) file) => FileStamp.Of(file.Location) != stamps[file.File.Path];
                if (replaced.Where(IsWritten).Select(f => f.File.Path).ToList() is { Count: > 0 } written)
                {
                    throw new DiscardUndoConflictException(written);
                }

                foreach (var file in replaced)
                {
                    if (IsWritten(file))
                    {
                        throw new DiscardUndoConflictException([file.File.Path]);
                    }

                    WorkingTreeFile.Delete(file.Location);
                }

                // The copies go only once the files are on the disk.
                await files.PutInPlaceAsync();
                backups.Delete(backup);
            },
            cancellationToken);
    }

    private static async Task<DiscardResult> DiscardAsync(
        WriteSession session,
        DiscardBackupStore backups,
        IReadOnlyList<string> paths,
        bool withoutBackup,
        CancellationToken cancellationToken)
    {
        var repository = session.Repository;
        var workingTree = repository.WorkingTree!;
        var entries = await ReadStatusAsync(repository, paths, cancellationToken);

        if (entries.FirstOrDefault(e => e.Kind == StatusEntryKind.Unmerged) is { } conflict)
        {
            throw new ArgumentException($"'{conflict.Path}' is in conflict; resolve the conflict or abort the merge instead.", nameof(paths));
        }

        if (entries.FirstOrDefault(e => e.Kind == StatusEntryKind.Untracked && e.IsDirectory) is { } nested)
        {
            throw new ArgumentException($"'{nested.Path}' holds another git repository; Burl does not delete it.", nameof(paths));
        }

        // Files marked with `git add --intent-to-add`: `restore` would leave them behind empty.
        var marked = entries.Where(e => e.Worktree is FileChange.Added or FileChange.Renamed or FileChange.Copied).Select(e => e.Path).ToList();
        var deletedMarks = await ReadDeletedMarksAsync(repository, entries, cancellationToken);
        var restore = entries.Where(e => e.Kind is StatusEntryKind.Changed or StatusEntryKind.RenamedOrCopied && e.Worktree != FileChange.Unmodified)
            .Select(RestoredPathOf)
            .Except(marked)
            .Except(deletedMarks)
            .ToList();
        var delete = entries.Where(e => e.Kind == StatusEntryKind.Untracked).Select(e => e.Path).Concat(marked).Distinct(StringComparer.Ordinal).ToList();
        var restored = restore.ToHashSet(StringComparer.Ordinal);
        var renamed = await RenamedInCase.FindUntrackedAsync(session, delete, cancellationToken);
        if (renamed.FirstOrDefault(file => !restored.Contains(file.Tracked)) is { } tracked)
        {
            throw new ArgumentException(
                $"'{tracked.Path}' is the file that the repository has as '{tracked.Tracked}', because this disk does not tell upper and lower case apart. Deleting it would delete that one: leave it out, or rename it back.",
                nameof(paths));
        }

        delete.RemoveAll(path => renamed.Any(file => file.Path == path));
        var deleted = delete.ToHashSet(StringComparer.Ordinal);
        foreach (var path in DeletedPaths(entries).Except(deletedMarks))
        {
            if (InTheWayOf(workingTree, path).FirstOrDefault(other => !deleted.Contains(other) || IsLinkToDirectoryOf(workingTree, other, path)) is { } lost)
            {
                throw new ArgumentException($"'{lost}' is in the place of '{path}' and would be lost; discard, move or delete it first.", nameof(paths));
            }
        }

        var files = restore.Select(path => (path, DiscardKind.Restored)).Concat(delete.Select(path => (path, DiscardKind.Deleted)))
            .Select(f => (Path: f.path, Location: RepositoryPath.ResolveInWorkingTree(workingTree, f.path), Kind: f.Item2))
            .ToList();
        if (files.Count == 0 && deletedMarks.Count == 0)
        {
            return new DiscardResult(BackupId: null, [], []);
        }

        await HeldFiles.EnsureNoneAsync(workingTree, files.Select(file => file.Path), cancellationToken);
        LongNames.EnsureNone(workingTree, restore);
        var contents = TreeChanges.Of(entries.Where(e => e.IndexObject is not null && restored.Contains(RestoredPathOf(e))).Select(e => (RestoredPathOf(e), e.IndexMode!, e.IndexObject!)));
        if (restore.Count > 0)
        {
            await WrittenContents.PrepareForChangedAsync(session, contents, cancellationToken);
        }

        // Copying large files takes seconds. A file written meanwhile has content that no copy holds.
        var stamps = files.ToDictionary(f => f.Path, f => FileStamp.Of(f.Location), StringComparer.Ordinal);
        bool IsChanged((string Path, string Location, DiscardKind Kind) file) => FileStamp.Of(file.Location) != stamps[file.Path];
        var backup = withoutBackup || files.Count == 0 ? null : await backups.CreateAsync(workingTree, DiscardCause.Discard, files, cancellationToken);
        if (files.Where(IsChanged).Select(f => f.Path).ToList() is { Count: > 0 } written)
        {
            if (backup is not null)
            {
                backups.Delete(backup);
            }

            throw new DiscardFilesChangedException(written);
        }

        var kept = new HashSet<string>(StringComparer.Ordinal);
        string StateAfter(string path, string location) => IsBelow(path, restored) ? DiscardBackupStore.Missing : DiscardBackupStore.StateOf(location);

        CheckoutHookFailedException? hookFailure = null;
        try
        {
            if (restore.Count > 0)
            {
                session.Space.EnsureEnough();
            }

            if (marked.Count + deletedMarks.Count > 0)
            {
                await session.RunOnPathsAsync(["rm", "--quiet", "--cached"], [.. marked, .. deletedMarks], CancellationToken.None);
            }

            if (restore.Count > 0)
            {
                hookFailure = await RestoreAsync(session, restore, stamps);
            }

            foreach (var file in files.Where(f => f.Kind == DiscardKind.Deleted && !IsBelow(f.Path, restored) && FileType.Of(f.Location) != FileKind.Directory))
            {
                if (IsChanged(file) && FileType.Of(file.Location) != FileKind.Missing)
                {
                    kept.Add(file.Path);
                }
                else
                {
                    WorkingTreeFile.Delete(workingTree, file.Location);
                }
            }

            if (kept.Count > 0)
            {
                throw new DiscardFilesChangedException([.. kept]);
            }
        }
        catch
        {
            if (backup is not null)
            {
                var discarded = files.Where(f => IsChanged(f) && !kept.Contains(f.Path)).ToDictionary(f => f.Path, f => StateAfter(f.Path, f.Location), StringComparer.Ordinal);
                await backups.CompletePartlyAsync(backup, discarded, CancellationToken.None);
            }

            throw;
        }

        if (backup is not null)
        {
            backup = await backups.CompleteAsync(backup, files.ToDictionary(f => f.Path, f => StateAfter(f.Path, f.Location), StringComparer.Ordinal), CancellationToken.None);
        }

        var result = new DiscardResult(backup?.Id, [.. files.Select(f => f.Path), .. deletedMarks], await FindStillChangedAsync(session, contents));
        return hookFailure is null ? result : throw new DiscardHookFailedException(result, hookFailure);
    }

    /// <summary>The files are discarded already, so a failure to look at them does not matter.</summary>
    private static async Task<IReadOnlyList<string>> FindStillChangedAsync(WriteSession session, TreeChanges restored)
    {
        try
        {
            return await AlwaysChanged.FindAsync(session, restored, CancellationToken.None);
        }
        catch (Exception ex) when (ex is GitCommandFailedException or GitTimeoutException or IOException)
        {
            return [];
        }
    }

    /// <summary>The files whose content is an object of the repository, as git would store it, so replacing them loses nothing.</summary>
    /// <param name="session">The write.</param>
    /// <param name="paths">Regular files.</param>
    /// <param name="cancellationToken">Cancels the reading.</param>
    private static async Task<IReadOnlySet<string>> StoredInGitAsync(WriteSession session, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        var objects = new List<(string Path, string ObjectId)>(paths.Count);
        foreach (var batch in PathBatches.Split(paths))
        {
            var hashed = await session.ReadAsync(["hash-object", "--", .. batch], cancellationToken);
            objects.AddRange(batch.Zip(Encoding.ASCII.GetString(hashed.StandardOutput.Span).Split('\n', StringSplitOptions.RemoveEmptyEntries)));
        }

        var stored = await MissingContents.ReadSizesAsync(session, objects.Select(file => file.ObjectId), cancellationToken);
        return objects.Where(file => stored.ContainsKey(file.ObjectId)).Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The files that are missing in the working tree, also those under a new name there.</summary>
    private static IEnumerable<string> DeletedPaths(IEnumerable<StatusEntry> entries) =>
        entries.Where(e => e.Worktree is FileChange.Deleted or FileChange.Renamed).Select(RestoredPathOf);

    /// <summary>
    /// The files that were marked with <c>git add --intent-to-add</c> and deleted since. The status shows them like a
    /// deleted empty file of HEAD, or as deleted on both sides when HEAD has the file.
    /// </summary>
    private static async Task<IReadOnlyList<string>> ReadDeletedMarksAsync(RepositoryContext repository, IReadOnlyList<StatusEntry> entries, CancellationToken cancellationToken)
    {
        var staged = entries.Where(e => e.Index != FileChange.Unmodified).ToLookup(e => e.Path, e => e.Index, StringComparer.Ordinal);
        var deleted = DeletedPaths(entries).Distinct(StringComparer.Ordinal).ToList();
        var marks = deleted.Where(path => staged[path].Contains(FileChange.Deleted)).ToList();
        foreach (var batch in PathBatches.Split(deleted.Where(path => !staged.Contains(path))))
        {
            var added = await repository.Runner.RunAsync(
                repository.Request(["diff", "--cached", "--name-only", "-z", "--no-renames", "--diff-filter=A", "--ita-visible-in-index", "--", .. batch]),
                cancellationToken);
            marks.AddRange(Encoding.UTF8.GetString(added.StandardOutput.Span).Split('\0', StringSplitOptions.RemoveEmptyEntries));
        }

        return marks;
    }

    /// <summary>
    /// Sets files back to the index. git ends with the exit code of the <c>post-checkout</c> hook, which runs after all
    /// files are written, so when each of them was written, only the hook failed; its failure is returned.
    /// </summary>
    private static async Task<CheckoutHookFailedException?> RestoreAsync(WriteSession session, IReadOnlyList<string> paths, Dictionary<string, FileStamp> before)
    {
        var workingTree = session.Repository.WorkingTree!;
        try
        {
            await session.RunOnPathsAsync(["restore", "--worktree"], paths, CancellationToken.None);
            return null;
        }
        catch (GitCommandFailedException failed) when (paths.All(path => FileStamp.Of(RepositoryPath.ResolveInWorkingTree(workingTree, path)) != before[path]))
        {
            return new CheckoutHookFailedException(failed.StandardError.Trim(), failed);
        }
    }

    /// <summary>The path that the index has. A file marked with <c>git add --intent-to-add</c> can look like a rename in the working tree.</summary>
    private static string RestoredPathOf(StatusEntry entry) => entry.Worktree == FileChange.Renamed ? entry.OriginalPath! : entry.Path;

    private static async Task<List<StatusEntry>> ReadStatusAsync(RepositoryContext repository, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        var entries = new List<StatusEntry>();
        foreach (var batch in PathBatches.Split(paths))
        {
            var result = await repository.Runner.RunAsync(
                repository.Request(["status", "--porcelain=v2", "-z", "--untracked-files=all", "--", .. batch]),
                cancellationToken);
            entries.AddRange(StatusParser.Parse(result.StandardOutput.Span).Entries.Where(e => e.Kind != StatusEntryKind.Ignored && e.Submodule is null));
        }

        // A file removed from the index but still on disk has two entries: the staged deletion and the untracked file.
        return [.. entries.DistinctBy(e => (e.Kind, e.Path))];
    }

    /// <summary>Whether one of the files has the name of a directory of <paramref name="path"/>, so only one of them can exist.</summary>
    private static bool IsBelow(string path, HashSet<string> files) => RepositoryPath.DirectoriesOf(path).Any(files.Contains);

    /// <summary>The files that writing <paramref name="path"/> removes: one with the name of its directory, or all in a directory with its name.</summary>
    private static IEnumerable<string> InTheWayOf(string workingTree, string path)
    {
        foreach (var directory in RepositoryPath.DirectoriesOf(path))
        {
            if (FileType.Of(RepositoryPath.ResolveInWorkingTree(workingTree, directory)) is not (FileKind.Directory or FileKind.Missing))
            {
                return [directory];
            }
        }

        var location = RepositoryPath.ResolveInWorkingTree(workingTree, path);
        return FileType.Of(location) == FileKind.Directory ? FilesIn(new DirectoryInfo(location), path) : [];
    }

    private static IEnumerable<string> FilesIn(DirectoryInfo directory, string path) =>
        directory.EnumerateFileSystemInfos().SelectMany(entry => entry is DirectoryInfo { LinkTarget: null } child
            ? FilesIn(child, $"{path}/{entry.Name}")
            : [$"{path}/{entry.Name}"]);

    /// <summary>Behind such a link <paramref name="path"/> names a file of another directory, which must not be copied or compared.</summary>
    private static bool IsLinkToDirectoryOf(string workingTree, string link, string path) =>
        path.StartsWith(link + "/", StringComparison.Ordinal) && Directory.Exists(RepositoryPath.ResolveInWorkingTree(workingTree, link));
}

/// <summary>Files changed after the discard, so putting the copies back would lose those changes.</summary>
public sealed class DiscardUndoConflictException(IReadOnlyList<string> paths)
    : Exception($"These files changed since, so the copies cannot be put back: {string.Join(", ", paths)}.")
{
    public IReadOnlyList<string> Paths => paths;
}

/// <summary>Another program wrote files while they were being discarded or copied, so their new content stays.</summary>
public sealed class DiscardFilesChangedException(IReadOnlyList<string> paths)
    : Exception($"Another program changed these files at the same moment, so they were left as they are: {string.Join(", ", paths)}.")
{
    public IReadOnlyList<string> Paths => paths;
}
