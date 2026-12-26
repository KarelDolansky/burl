using Burl.Core.Files;

namespace Burl.Core.Repositories;

/// <summary>Where a repository is by its files, also when git does not recognize it.</summary>
/// <param name="Path">The folder that has the <c>.git</c>.</param>
/// <param name="GitDirectory">The git directory of the worktree.</param>
/// <param name="CommonDirectory">The git directory shared by all worktrees.</param>
internal sealed record GitFolder(string Path, string GitDirectory, string CommonDirectory)
{
    private const string LinkToDirectory = "gitdir: ";

    /// <summary>The first one from a folder up; <see langword="null"/> when there is none, also for a bare repository.</summary>
    public static GitFolder? Find(string directory)
    {
        for (var folder = directory; folder is not null; folder = System.IO.Path.GetDirectoryName(folder))
        {
            var link = System.IO.Path.Combine(folder, ".git");
            if (System.IO.Path.Exists(link))
            {
                return GitDirectoryOf(link) is { } gitDirectory && Read(gitDirectory, "commondir") is { } common
                    ? new GitFolder(folder, gitDirectory, System.IO.Path.GetFullPath(WithoutEnd(common), gitDirectory))
                    : null;
            }
        }

        return null;
    }

    /// <summary>Whether it has what git needs besides HEAD and the config.</summary>
    public bool HasObjectsAndRefs =>
        Directory.Exists(System.IO.Path.Combine(CommonDirectory, "objects")) && Directory.Exists(System.IO.Path.Combine(CommonDirectory, "refs"));

    /// <returns>Empty when the file is not there; <see langword="null"/> when it cannot be read.</returns>
    public static string? Read(params string[] path)
    {
        try
        {
            return SharedFileReader.TryReadText(System.IO.Path.Combine(path)) ?? string.Empty;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Whether a file has nothing in it, or only the zeros that a power failure leaves.</summary>
    public static bool IsBlank(string content) => content.All(character => character == '\0' || char.IsWhiteSpace(character));

    /// <summary>A path cannot have the zeros that a damaged file ends with.</summary>
    private static string WithoutEnd(string content) => content.TrimEnd('\0', '\r', '\n', ' ');

    private static string? GitDirectoryOf(string link)
    {
        if (Directory.Exists(link))
        {
            return link;
        }

        return Read(link) is { } content && WithoutEnd(content) is var target && target.StartsWith(LinkToDirectory, StringComparison.Ordinal)
            ? System.IO.Path.GetFullPath(target[LinkToDirectory.Length..], System.IO.Path.GetDirectoryName(link)!)
            : null;
    }
}
