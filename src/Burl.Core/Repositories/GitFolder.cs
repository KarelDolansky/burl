using Burl.Core.Files;

namespace Burl.Core.Repositories;

/// <summary>Where a repository is by its files, also when git does not recognize it.</summary>
/// <param name="Path">The folder that has the <c>.git</c>.</param>
/// <param name="GitDirectory">The git directory of the worktree.</param>
/// <param name="CommonDirectory">The git directory shared by all worktrees.</param>
internal sealed record GitFolder(string Path, string GitDirectory, string CommonDirectory)
{
    private const string LinkToDirectory = "gitdir: ";
    private const string LinkToRef = "ref: ";

    /// <summary>More is in none of the files that are read here.</summary>
    private const long MaxLength = 1L << 28;

    /// <summary>
    /// The first one from a folder up; <see langword="null"/> when there is none. As git does, it goes on past a <c>.git</c> without
    /// a repository. A folder that only looks like a bare repository can also be one of the user's files, so it counts only when
    /// there is no other one above.
    /// </summary>
    public static GitFolder? Find(string directory)
    {
        GitFolder? bare = null;
        for (var folder = directory; folder is not null; folder = System.IO.Path.GetDirectoryName(folder))
        {
            if (At(folder) is { } found)
            {
                return found;
            }

            if (bare is null && new GitFolder(folder, folder, folder) is { HasObjectsAndRefs: true } itself && File.Exists(System.IO.Path.Combine(folder, "config")))
            {
                bare = itself;
            }
        }

        return bare;
    }

    /// <summary>The one that a folder has a <c>.git</c> of; <see langword="null"/> without one.</summary>
    public static GitFolder? At(string folder) =>
        GitDirectoryOf(System.IO.Path.Combine(folder, ".git")) is { } gitDirectory
        && Read(gitDirectory, "commondir") is { } common
        && new GitFolder(folder, gitDirectory, System.IO.Path.GetFullPath(WithoutEnd(common), gitDirectory)) is { HasObjectsAndRefs: true } found
            ? found
            : null;

    /// <summary>The commit that HEAD names, by the files alone; <see langword="null"/> without one.</summary>
    /// <param name="idLength">The number of characters of an id.</param>
    public string? ReadCommit(int idLength)
    {
        var head = WithoutEnd(Read(GitDirectory, "HEAD") ?? string.Empty);
        if (!head.StartsWith(LinkToRef, StringComparison.Ordinal))
        {
            return IsId(head) ? head : null;
        }

        var name = head[LinkToRef.Length..];
        if (!name.StartsWith("refs/", StringComparison.Ordinal) || name.Split('/').Contains(".."))
        {
            return null;
        }

        return new[] { WithoutEnd(Read(CommonDirectory, name) ?? string.Empty) }
            .Concat((Read(CommonDirectory, "packed-refs") ?? string.Empty).Split('\n').Select(line => line.TrimEnd('\r').Split(' ', 2)).Where(fields => fields.Length == 2 && fields[1] == name).Select(fields => fields[0]))
            .FirstOrDefault(IsId);

        bool IsId(string text) => text.Length == idLength && text.All(char.IsAsciiHexDigitLower);
    }

    /// <summary>Whether it has what git needs besides HEAD and the config.</summary>
    public bool HasObjectsAndRefs =>
        Directory.Exists(System.IO.Path.Combine(CommonDirectory, "objects")) && Directory.Exists(System.IO.Path.Combine(CommonDirectory, "refs"));

    /// <summary>Reads a file. A pipe or a device has no length, and reading it may never end, so it counts as empty.</summary>
    /// <returns>Empty when the file is not there; <see langword="null"/> when it cannot be read or is too long.</returns>
    public static string? Read(params string[] path)
    {
        try
        {
            var file = new FileInfo(System.IO.Path.Combine(path));
            var length = (file.LinkTarget is null ? file : file.ResolveLinkTarget(returnFinalTarget: true)) is FileInfo { Exists: true } target ? target.Length : 0;
            return length > MaxLength ? null
                : length == 0 ? string.Empty
                : SharedFileReader.TryReadText(file.FullName) ?? string.Empty;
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
