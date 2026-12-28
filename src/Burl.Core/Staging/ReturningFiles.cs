using System.Globalization;
using Burl.Core.Content;
using Burl.Core.Repositories;
using Burl.Core.Storage;

namespace Burl.Core.Staging;

/// <summary>
/// Puts copies of discarded files back in two steps: first all of them are written into a directory of their own in the
/// working tree, then they are moved to their places. What can fail (a full disk, a missing copy) fails in the first
/// step, while the files are still as they were. git ignores the directory, so nobody commits what a crash leaves there;
/// the next undo of the same discard removes it.
/// </summary>
internal sealed class ReturningFiles : IDisposable
{
    /// <summary>FAT keeps only every second second.</summary>
    private static readonly TimeSpan CoarsestFileTime = TimeSpan.FromSeconds(2);

    private readonly DiscardBackupStore _backups;
    private readonly DiscardBackup _backup;
    private readonly string _workingTree;
    private readonly DirectoryInfo _directory;
    private readonly List<(DiscardedFile File, string Temporary)> _files = [];

    /// <param name="backups">Keeps the copies.</param>
    /// <param name="backup">The discard.</param>
    /// <param name="workingTree">The top level.</param>
    public ReturningFiles(DiscardBackupStore backups, DiscardBackup backup, string workingTree)
    {
        _backups = backups;
        _backup = backup;
        _workingTree = workingTree;
        _directory = DirectoryOf(backup, workingTree);
    }

    /// <summary>Whether an undo of the discard did not run to its end.</summary>
    public static bool AreLeft(DiscardBackup backup, string workingTree) => DirectoryOf(backup, workingTree).Exists;

    /// <summary>Writes the files, to the disk too, so that a power cut cannot leave half a file in place.</summary>
    /// <param name="files">Files with a copy, and symbolic links.</param>
    /// <param name="cancellationToken">Cancels the copying.</param>
    public async Task PrepareAsync(IEnumerable<DiscardedFile> files, CancellationToken cancellationToken)
    {
        Remove();
        _directory.Create();
        await File.WriteAllTextAsync(Path.Combine(_directory.FullName, ".gitignore"), "*\n", cancellationToken);
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var temporary = Path.Combine(_directory.FullName, _files.Count.ToString(CultureInfo.InvariantCulture));
            _files.Add((file, temporary));
            if (file.LinkTarget is { } target)
            {
                // Shows whether the user may create links, which needs a permission on Windows.
                File.CreateSymbolicLink(temporary, target);
                continue;
            }

            File.Copy(_backups.CopyOf(_backup, file), temporary);
            // The copy has the time of the discarded file.
            var time = TimeInPlaceOf(RepositoryPath.ResolveInWorkingTree(_workingTree, file.Path));
            ReadOnlyFile.Change(temporary, () => File.SetLastWriteTimeUtc(temporary, time));
            if (file.UnixMode is { } mode && !OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(temporary, (UnixFileMode)mode);
            }
        }

        await DiskFlush.FilesAsync([.. _files.Where(f => f.File.LinkTarget is null).Select(f => f.Temporary)], cancellationToken);
    }

    /// <summary>Moves the prepared files to their places. An existing file is never replaced.</summary>
    /// <exception cref="IOException">A place is taken, or another program holds a file; the undo can be repeated.</exception>
    public async Task PutInPlaceAsync()
    {
        var written = new List<string>(_files.Count);
        foreach (var (file, temporary) in _files)
        {
            var location = RepositoryPath.ResolveInWorkingTree(_workingTree, file.Path);
            if (FileType.Of(location) == FileKind.Directory)
            {
                DeleteEmpty(new DirectoryInfo(location));
            }

            Directory.CreateDirectory(Path.GetDirectoryName(location)!);
            if (file.LinkTarget is { } target)
            {
                CreateSymbolicLink(location, target);
            }
            else
            {
                await FileReplacement.RunAsync(() => File.Move(temporary, location), CancellationToken.None);
                written.Add(location);
            }
        }

        Dispose();
        await DiskFlush.FilesAsync(written, CancellationToken.None);
    }

    /// <summary>Removes the directory with the files that were not moved. The copies are still in the store then.</summary>
    public void Dispose()
    {
        try
        {
            Remove();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Another program has one of the files open; the next undo removes them.
        }
    }

    private void Remove()
    {
        _directory.Refresh();
        if (!_directory.Exists)
        {
            return;
        }

        foreach (var file in _directory.EnumerateFileSystemInfos())
        {
            WorkingTreeFile.Delete(file.FullName);
        }

        _directory.Delete();
    }

    private static DirectoryInfo DirectoryOf(DiscardBackup backup, string workingTree) =>
        new(RepositoryPath.ResolveInWorkingTree(workingTree, $".burl-undo-{backup.Id}"));

    /// <summary>
    /// The time for a file that replaces the one at <paramref name="location"/>. git on Windows takes a file for unchanged
    /// when its size and the second of its time are what the index has noted, so the time has to be another one, also when
    /// the clock was set back or a file server has its own.
    /// </summary>
    private DateTime TimeInPlaceOf(string location)
    {
        var now = _backups.Now;
        var replaced = File.GetLastWriteTimeUtc(location);
        return (now - replaced).Duration() < CoarsestFileTime ? replaced + CoarsestFileTime : now;
    }

    /// <summary>Deletes directories without files. A file that another program created in there meanwhile stops it.</summary>
    private static void DeleteEmpty(DirectoryInfo directory)
    {
        foreach (var child in directory.EnumerateDirectories().Where(child => child.LinkTarget is null))
        {
            DeleteEmpty(child);
        }

        directory.Delete();
    }

    /// <summary>Windows has two kinds of links; like git, this takes the one of what the target is now.</summary>
    private static void CreateSymbolicLink(string location, string target)
    {
        if (Directory.Exists(Path.Combine(Path.GetDirectoryName(location)!, target)))
        {
            Directory.CreateSymbolicLink(location, target);
        }
        else
        {
            File.CreateSymbolicLink(location, target);
        }
    }
}
