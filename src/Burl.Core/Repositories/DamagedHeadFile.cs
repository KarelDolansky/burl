using System.Text.RegularExpressions;

namespace Burl.Core.Repositories;

/// <summary>
/// Finds a repository whose file HEAD a power failure left empty. git does not take its folder for a repository then, although
/// nothing else is lost, and looks for one in the folders above.
/// </summary>
internal static partial class DamagedHeadFile
{
    /// <exception cref="NotARepositoryException">HEAD is damaged, and the rest is there.</exception>
    public static void EnsureNone(GitFolder folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        if (!folder.HasObjectsAndRefs || !IsIn(folder.GitDirectory))
        {
            return;
        }

        var (line, meaning) = LineOf(folder.GitDirectory);
        throw new NotARepositoryException(
            $"The repository in '{folder.Path}' is there, but its file '{Path.Combine(folder.GitDirectory, "HEAD")}' is empty or missing, as after a power failure, so git does not recognize it. "
            + $"Your files, commits and branches are as they were. Write one line to that file: '{line}'{meaning}.");
    }

    /// <summary>
    /// Whether HEAD is missing or says nothing. One that is a symbolic link (<c>core.preferSymlinkRefs</c>) leads nowhere when the
    /// branch is packed, and git still reads it.
    /// </summary>
    public static bool IsIn(string gitDirectory) =>
        new FileInfo(Path.Combine(gitDirectory, "HEAD")).LinkTarget is null
        && GitFolder.Read(gitDirectory, "HEAD") is { } head
        && GitFolder.IsBlank(head);

    /// <summary>With the reftable format the branch is not in the file, which is only there for older versions of git.</summary>
    private static (string Line, string Meaning) LineOf(string gitDirectory)
    {
        if (Directory.Exists(Path.Combine(gitDirectory, "reftable")))
        {
            return ("ref: refs/heads/.invalid", string.Empty);
        }

        var last = LastBranch().Matches(GitFolder.Read(gitDirectory, "logs", "HEAD") ?? string.Empty).LastOrDefault()?.Groups["branch"].Value;
        return last is null || CommitId().IsMatch(last)
            ? ("ref: refs/heads/<branch>", ", with the name of the branch that you were on")
            : ("ref: refs/heads/" + last, ", the branch that you were on last");
    }

    [GeneratedRegex(@"\t(checkout: moving from \S+ to |rebase.*: returning to refs/heads/)(?<branch>\S+)\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex LastBranch();

    [GeneratedRegex("^[0-9a-f]{7,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex CommitId();
}
