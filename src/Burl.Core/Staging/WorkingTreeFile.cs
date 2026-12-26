using Burl.Core.Content;
using Burl.Core.Repositories;

namespace Burl.Core.Staging;

/// <summary>Finds files in the working tree and removes them as git does.</summary>
internal static class WorkingTreeFile
{
    /// <summary>Whether every directory of the path is one: behind a link the path names a file that git does not track.</summary>
    public static bool IsInItsDirectory(string workingTree, string path) =>
        RepositoryPath.DirectoriesOf(path).All(directory => FileType.Of(RepositoryPath.ResolveInWorkingTree(workingTree, directory)) == FileKind.Directory);

    /// <summary>
    /// Deletes a file or symlink, and its directory and the ones above while they are empty, up to (not including) the
    /// working tree. A directory that cannot be removed stays, such as the current directory of another program on Windows.
    /// </summary>
    /// <param name="workingTree">The top level.</param>
    /// <param name="location">From <see cref="RepositoryPath.ResolveInWorkingTree"/>.</param>
    public static void Delete(string workingTree, string location)
    {
        Delete(location);
        var directory = Path.GetDirectoryName(location)!;
        try
        {
            while (RepositoryPath.IsBelow(workingTree, directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
            {
                Directory.Delete(directory);
                directory = Path.GetDirectoryName(directory)!;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The file is deleted; git leaves such a directory behind too.
        }
    }

    /// <summary>Deletes a file or symlink. Windows refuses a read-only one and has another call for a link to a directory.</summary>
    public static void Delete(string location)
    {
        var file = new FileInfo(location);
        if (OperatingSystem.IsWindows())
        {
            if (file.LinkTarget is not null && file.Attributes.HasFlag(FileAttributes.Directory))
            {
                Directory.Delete(location);
                return;
            }

            if (file.Exists && file.IsReadOnly)
            {
                file.IsReadOnly = false;
            }
        }

        file.Delete();
    }
}
