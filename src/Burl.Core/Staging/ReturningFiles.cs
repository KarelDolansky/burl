using Burl.Core.Content;
using Burl.Core.Repositories;
using Burl.Core.Storage;

namespace Burl.Core.Staging;

/// <summary>
/// Puts copies of discarded files back in two steps: first all of them are written beside the places where they
/// belong, then they are moved there. What can fail (a full disk, a missing copy, a directory without the permission to
/// write) fails in the first step, while the working tree is still as it was.
/// </summary>
/// <param name="backups">Keeps the copies.</param>
/// <param name="backup">The discard.</param>
/// <param name="workingTree">The top level.</param>
internal sealed class ReturningFiles(DiscardBackupStore backups, DiscardBackup backup, string workingTree) : IDisposable
{
    private readonly List<(DiscardedFile File, string Temporary)> _files = [];

    /// <summary>Writes the files under temporary names, to the disk too, so that a power cut cannot leave half a file in place.</summary>
    /// <param name="files">Files with a copy, and symbolic links.</param>
    /// <param name="cancellationToken">Cancels the copying.</param>
    public async Task PrepareAsync(IEnumerable<DiscardedFile> files, CancellationToken cancellationToken)
    {
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var temporary = Path.Combine(ExistingDirectoryOf(file.Path), $".{Guid.NewGuid():N}.burl-undo");
            _files.Add((file, temporary));
            if (file.LinkTarget is { } target)
            {
                // Shows whether the user may create links, which needs a permission on Windows.
                File.CreateSymbolicLink(temporary, target);
                continue;
            }

            File.Copy(backups.CopyOf(backup, file), temporary);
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
            var location = Resolve(file.Path);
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

        await DiskFlush.FilesAsync(written, CancellationToken.None);
    }

    /// <summary>Deletes the temporary files that are left.</summary>
    public void Dispose()
    {
        foreach (var (_, temporary) in _files.Where(f => FileType.Of(f.Temporary) != FileKind.Missing))
        {
            WorkingTreeFile.Delete(temporary);
        }
    }

    private string Resolve(string path) => RepositoryPath.ResolveInWorkingTree(workingTree, path);

    /// <summary>The directory that holds the first part of the path that is not a directory now.</summary>
    private string ExistingDirectoryOf(string path)
    {
        var first = RepositoryPath.DirectoriesOf(path).FirstOrDefault(directory => FileType.Of(Resolve(directory)) != FileKind.Directory) ?? path;
        return Path.GetDirectoryName(Resolve(first))!;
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
