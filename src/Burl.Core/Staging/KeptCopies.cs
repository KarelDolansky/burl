using Burl.Core.Content;
using Burl.Core.Repositories;

namespace Burl.Core.Staging;

/// <summary>
/// Copies of files made before a git command that may replace or delete them, so what it took away can be restored like
/// a discard. Copies of files that the command left alone are deleted again.
/// </summary>
internal sealed class KeptCopies
{
    private readonly DiscardBackupStore _backups;
    private readonly string _workingTree;
    private readonly DiscardBackup? _backup;
    private readonly Dictionary<string, FileStamp> _stamps;

    private KeptCopies(DiscardBackupStore backups, string workingTree, DiscardBackup? backup, Dictionary<string, FileStamp> stamps)
    {
        _backups = backups;
        _workingTree = workingTree;
        _backup = backup;
        _stamps = stamps;
    }

    /// <param name="backups">Keeps the copies.</param>
    /// <param name="workingTree">The top level.</param>
    /// <param name="cause">What the command is for.</param>
    /// <param name="paths">The files it may replace; those that do not exist have nothing to keep.</param>
    /// <param name="withoutBackup">Make no copies (the user agreed after <see cref="DiscardBackupTooLargeException"/>).</param>
    /// <param name="cancellationToken">Cancels the copy.</param>
    /// <exception cref="InvalidRepositoryPathException">A path is one that Burl does not touch.</exception>
    /// <exception cref="DiscardBackupTooLargeException">The files are too large to copy.</exception>
    /// <exception cref="DiscardFilesChangedException">Another program wrote files while they were copied.</exception>
    public static async Task<KeptCopies> MakeAsync(
        DiscardBackupStore backups,
        string workingTree,
        DiscardCause cause,
        IEnumerable<string> paths,
        bool withoutBackup,
        CancellationToken cancellationToken)
    {
        var files = withoutBackup ? [] : paths.Distinct(StringComparer.Ordinal)
            .Where(path => IsInItsDirectory(workingTree, path))
            .Select(path => (Path: path, Location: RepositoryPath.ResolveInWorkingTree(workingTree, path), Kind: DiscardKind.Restored))
            .Where(file => FileType.Of(file.Location) is FileKind.Regular or FileKind.SymbolicLink)
            .ToList();
        var stamps = files.ToDictionary(file => file.Path, file => FileStamp.Of(file.Location), StringComparer.Ordinal);
        if (files.Count == 0)
        {
            return new KeptCopies(backups, workingTree, backup: null, stamps);
        }

        var backup = await backups.CreateAsync(workingTree, cause, files, cancellationToken);
        var written = files.Where(file => FileStamp.Of(file.Location) != stamps[file.Path]).Select(file => file.Path).ToList();
        if (written.Count > 0)
        {
            backups.Delete(backup);
            throw new DiscardFilesChangedException(written);
        }

        return new KeptCopies(backups, workingTree, backup, stamps);
    }

    /// <summary>Call it when the command ended, also when it failed: git may have replaced some of the files by then.</summary>
    /// <returns>Id of the backup that restores the files that were replaced or deleted; <see langword="null"/> when there are none.</returns>
    public async Task<string?> CompleteAsync()
    {
        if (_backup is null)
        {
            return null;
        }

        var replaced = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in _backup.Files)
        {
            var isInItsDirectory = IsInItsDirectory(_workingTree, file.Path);
            var location = isInItsDirectory ? RepositoryPath.ResolveInWorkingTree(_workingTree, file.Path) : null;
            var state = location is null ? DiscardBackupStore.Missing : DiscardBackupStore.StateOf(location);
            if (location is null || FileStamp.Of(location) != _stamps[file.Path] || state != _backups.OriginalStateOf(_backup, file))
            {
                replaced.Add(file.Path, state);
            }
        }

        await _backups.CompletePartlyAsync(_backup, replaced, CancellationToken.None);
        return replaced.Count == 0 ? null : _backup.Id;
    }

    /// <summary>Whether every directory of the path is one: behind a link the path names a file that git does not track.</summary>
    private static bool IsInItsDirectory(string workingTree, string path) =>
        RepositoryPath.DirectoriesOf(path).All(directory => FileType.Of(RepositoryPath.ResolveInWorkingTree(workingTree, directory)) == FileKind.Directory);
}
