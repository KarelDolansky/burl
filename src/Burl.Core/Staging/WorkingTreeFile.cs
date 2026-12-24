namespace Burl.Core.Staging;

/// <summary>Removes files from the working tree as git does.</summary>
internal static class WorkingTreeFile
{
    /// <summary>Deletes a file or symlink, and its directory and the ones above while they are empty, up to (not including) the working tree.</summary>
    /// <param name="workingTree">The top level.</param>
    /// <param name="location">From <see cref="Repositories.RepositoryPath.ResolveInWorkingTree"/>.</param>
    public static void Delete(string workingTree, string location)
    {
        File.Delete(location);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workingTree));
        var current = Path.GetDirectoryName(Path.GetFullPath(location))!;
        while (current.Length > root.Length
            && current.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            && !Directory.EnumerateFileSystemEntries(current).Any())
        {
            Directory.Delete(current);
            current = Path.GetDirectoryName(current)!;
        }
    }
}
