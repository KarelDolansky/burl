using Burl.Core.Ssh;

namespace Burl.Core.Repositories;

/// <summary>
/// Where git has to end its search for a repository: the folder above the one that has the <c>.git</c>. That is the folder in
/// which the commands run, or with <c>core.worktree</c> one above it.
/// </summary>
internal static class RepositorySearchEnd
{
    private const string GitDirectoryName = ".git";

    /// <param name="commandDirectory">The folder in which the commands run.</param>
    /// <param name="gitDirectory">The git directory of the worktree.</param>
    /// <returns><see langword="null"/> when there is no folder above, or git's list of folders cannot name it.</returns>
    public static string? Of(string commandDirectory, string gitDirectory)
    {
        var holder = Path.GetFileName(gitDirectory) == GitDirectoryName && Path.GetDirectoryName(gitDirectory) is { } parent && IsAbove(parent, commandDirectory, Path.DirectorySeparatorChar)
            ? parent
            : commandDirectory;
        return Path.GetDirectoryName(holder) is { } end && !end.Contains(Path.PathSeparator, StringComparison.Ordinal) ? end : null;
    }

    /// <summary><inheritdoc cref="Of" path="/summary"/> For a repository on a server.</summary>
    /// <inheritdoc cref="Of" path="/param"/>
    /// <inheritdoc cref="Of" path="/returns"/>
    public static string? OfRemote(string commandDirectory, string gitDirectory)
    {
        var parent = PosixPath.Resolve(gitDirectory, "..");
        var holder = gitDirectory.EndsWith("/" + GitDirectoryName, StringComparison.Ordinal) && IsAbove(parent, commandDirectory, '/') ? parent : commandDirectory;
        var end = PosixPath.Resolve(holder, "..");
        return holder == "/" || end.Contains(':', StringComparison.Ordinal) ? null : end;
    }

    private static bool IsAbove(string folder, string other, char separator) =>
        other.StartsWith(folder.EndsWith(separator) ? folder : folder + separator, StringComparison.Ordinal);
}
