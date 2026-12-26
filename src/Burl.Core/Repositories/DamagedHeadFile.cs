using System.Text;
using System.Text.RegularExpressions;
using Burl.Core.Files;

namespace Burl.Core.Repositories;

/// <summary>
/// Finds a repository whose file HEAD a power failure left empty. git does not take its folder for a repository then, although
/// nothing else is lost, and looks for one in the folders above.
/// </summary>
internal static partial class DamagedHeadFile
{
    private const string LinkToDirectory = "gitdir: ";

    /// <param name="directory">The folder in which the user looks for a repository.</param>
    /// <returns><see langword="null"/> when the first repository from there up has a HEAD, or when there is none.</returns>
    public static NotARepositoryException? Find(string directory)
    {
        for (var folder = directory; folder is not null; folder = Path.GetDirectoryName(folder))
        {
            var link = Path.Combine(folder, ".git");
            if (Path.Exists(link))
            {
                return GitDirectoryOf(link) is { } gitDirectory && IsRepositoryWithoutHead(gitDirectory) ? Describe(folder, gitDirectory) : null;
            }
        }

        return null;
    }

    private static string? GitDirectoryOf(string link)
    {
        if (Directory.Exists(link))
        {
            return link;
        }

        return Read(link)?.Trim() is { } target && target.StartsWith(LinkToDirectory, StringComparison.Ordinal) ? Path.GetFullPath(target[LinkToDirectory.Length..], Path.GetDirectoryName(link)!) : null;
    }

    /// <summary>
    /// Whether HEAD is missing or says nothing. One that is a symbolic link (<c>core.preferSymlinkRefs</c>) leads nowhere when the
    /// branch is packed, and git still reads it.
    /// </summary>
    public static bool IsIn(string gitDirectory) =>
        new FileInfo(Path.Combine(gitDirectory, "HEAD")).LinkTarget is null
        && Read(Path.Combine(gitDirectory, "HEAD")) is { } head
        && head.All(character => character == '\0' || char.IsWhiteSpace(character));

    /// <summary>A linked worktree has its objects and refs in the directory that the file <c>commondir</c> names.</summary>
    private static bool IsRepositoryWithoutHead(string gitDirectory) =>
        (File.Exists(Path.Combine(gitDirectory, "commondir")) || (Directory.Exists(Path.Combine(gitDirectory, "objects")) && Directory.Exists(Path.Combine(gitDirectory, "refs"))))
        && IsIn(gitDirectory);

    private static NotARepositoryException Describe(string folder, string gitDirectory)
    {
        var (line, meaning) = LineOf(gitDirectory);
        return new NotARepositoryException(
            $"The repository in '{folder}' is there, but its file '{Path.Combine(gitDirectory, "HEAD")}' is empty or missing, as after a power failure, so git does not recognize it. "
            + $"Your files, commits and branches are as they were. Write one line to that file: '{line}'{meaning}.");
    }

    /// <summary>With the reftable format the branch is not in the file, which is only there for older versions of git.</summary>
    private static (string Line, string Meaning) LineOf(string gitDirectory)
    {
        if (Directory.Exists(Path.Combine(gitDirectory, "reftable")))
        {
            return ("ref: refs/heads/.invalid", string.Empty);
        }

        var last = LastBranch().Matches(Read(Path.Combine(gitDirectory, "logs", "HEAD")) ?? string.Empty).LastOrDefault()?.Groups["branch"].Value;
        return last is null || CommitId().IsMatch(last)
            ? ("ref: refs/heads/<branch>", ", with the name of the branch that you were on")
            : ("ref: refs/heads/" + last, ", the branch that you were on last");
    }

    /// <returns>Empty when the file is not there; <see langword="null"/> when it cannot be read.</returns>
    private static string? Read(string file)
    {
        try
        {
            using var stream = SharedFileReader.TryOpen(file);
            if (stream is null)
            {
                return string.Empty;
            }

            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"\t(checkout: moving from \S+ to |rebase.*: returning to refs/heads/)(?<branch>\S+)\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex LastBranch();

    [GeneratedRegex("^[0-9a-f]{7,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex CommitId();
}
