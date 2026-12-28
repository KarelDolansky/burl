using System.Text.RegularExpressions;

namespace Burl.Core.Repositories;

/// <summary>
/// Validates repository-relative paths from requests: forward slashes, no absolute or drive paths, no <c>.</c> or
/// <c>..</c> segments, nothing inside a <c>.git</c> directory (including the NTFS aliases git itself rejects:
/// <c>GIT~1</c>, trailing dots and spaces, <c>.git::$INDEX_ALLOCATION</c>). A backslash separates directories and a
/// letter with a colon names a drive on Windows; elsewhere they are ordinary characters of a name.
/// </summary>
public static partial class RepositoryPath
{
    /// <summary>As many links as Linux follows for one path before it gives up.</summary>
    private const int MaxLinks = 40;

    private const string LiteralPrefix = @"\\?\";
    private const string UncPrefix = @"\\?\UNC\";

    /// <returns>The path as git names it: with forward slashes, otherwise unchanged.</returns>
    /// <exception cref="InvalidRepositoryPathException">The path could leave the repository or enter <c>.git</c>.</exception>
    public static string Validate(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            throw Invalid(path, "it is empty");
        }

        if (path.AsSpan().IndexOfAny('\0', '\n', '\r') >= 0)
        {
            throw Invalid(path, "it contains a control character");
        }

        var normalised = OperatingSystem.IsWindows() ? path.Replace('\\', '/') : path;
        if (normalised.StartsWith('/') || (OperatingSystem.IsWindows() && DrivePrefix().IsMatch(normalised)))
        {
            throw Invalid(path, "it is absolute");
        }

        foreach (var segment in normalised.Split('/'))
        {
            if (segment.Length == 0 || segment is "." or "..")
            {
                throw Invalid(path, "it has an empty, '.' or '..' segment");
            }

            if (IsGitDirectory(segment))
            {
                throw Invalid(path, "it is inside a .git directory");
            }
        }

        return normalised;
    }

    /// <summary>Validates a directory, which may end with a separator.</summary>
    /// <returns>The path without the separator at its end.</returns>
    /// <exception cref="InvalidRepositoryPathException">The path could leave the repository or enter <c>.git</c>.</exception>
    public static string ValidateDirectory(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Validate(path.EndsWith('/') || (OperatingSystem.IsWindows() && path.EndsWith('\\')) ? path[..^1] : path);
    }

    /// <summary>The directories of a repository-relative path, outermost first.</summary>
    internal static IEnumerable<string> DirectoriesOf(string path)
    {
        for (var slash = path.IndexOf('/', StringComparison.Ordinal); slash >= 0; slash = path.IndexOf('/', slash + 1))
        {
            yield return path[..slash];
        }
    }

    /// <summary>
    /// The absolute location of a working-tree path, after checking that no directory on the way is a symlink that
    /// leads outside the working tree or into a <c>.git</c> directory. The file itself may be a symlink: git shows a
    /// symlink's target, not its content.
    /// </summary>
    /// <returns>The location as <see cref="Literal"/> names it.</returns>
    /// <exception cref="InvalidRepositoryPathException">The path is invalid, leaves the working tree or enters <c>.git</c>.</exception>
    public static string ResolveInWorkingTree(string workingTree, string path)
    {
        var segments = Validate(path).Split('/');
        var root = ResolveFinal(Path.GetFullPath(workingTree));
        var directory = FollowLinks(root, segments[..^1])
            ?? throw Invalid(path, "the links on the way lead in a circle");
        if (!IsInside(root, directory))
        {
            throw Invalid(path, "a directory on the way is a link that leads outside the working tree");
        }

        if (directory[root.Length..].Split(Path.DirectorySeparatorChar).Any(IsGitDirectory))
        {
            throw Invalid(path, "a directory on the way is a link that leads into a .git directory");
        }

        return Literal(Path.Combine(directory, segments[^1]));
    }

    /// <summary>
    /// The path that names exactly this file. Windows takes a device for some names (<c>nul</c>, <c>aux.c</c>) and drops
    /// dots and spaces at the end of a name, so <c>a.</c> would be the file <c>a</c>. Other programs do create such files,
    /// and git lists them; the <c>\\?\</c> prefix reaches them.
    /// </summary>
    private static string Literal(string location)
    {
        if (!OperatingSystem.IsWindows() || string.Equals(Path.GetFullPath(location), location, StringComparison.Ordinal))
        {
            return location;
        }

        return location.StartsWith(@"\\", StringComparison.Ordinal) ? UncPrefix + location[2..] : LiteralPrefix + location;
    }

    /// <summary>Whether a location of <see cref="ResolveInWorkingTree"/> is below a directory.</summary>
    internal static bool IsBelow(string directory, string location)
    {
        var plain = location.StartsWith(UncPrefix, StringComparison.Ordinal) ? @"\\" + location[UncPrefix.Length..]
            : location.StartsWith(LiteralPrefix, StringComparison.Ordinal) ? location[LiteralPrefix.Length..]
            : location;
        var root = ResolveFinal(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)));
        return IsInside(root, plain) && plain.Length > root.Length;
    }

    private static bool IsGitDirectory(string segment)
    {
        var stream = segment.IndexOf(':', StringComparison.Ordinal);
        var comparable = (stream < 0 ? segment : segment[..stream]).TrimEnd('.', ' ');
        return comparable.Equals(".git", StringComparison.OrdinalIgnoreCase) || GitShortName().IsMatch(comparable);
    }

    /// <summary>The path as git reports it, without links on the way.</summary>
    /// <param name="path">A full path.</param>
    internal static string WithoutLinks(string path)
    {
        var root = Path.GetPathRoot(path)!;
        return FollowLinks(root, path[root.Length..].Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) ?? path;
    }

    /// <summary>
    /// The directory reached from <paramref name="start"/>, with every link on the way followed one step at a time: the
    /// target of a link can lead through another link, and <c>..</c> after a link is the parent of that link's target.
    /// </summary>
    /// <returns><see langword="null"/> when the links never end.</returns>
    private static string? FollowLinks(string start, IEnumerable<string> segments)
    {
        var current = start;
        var pending = new Stack<string>(segments.Reverse());
        var links = 0;
        while (pending.TryPop(out var segment))
        {
            if (segment is "" or ".")
            {
                continue;
            }

            if (segment == "..")
            {
                current = Path.GetDirectoryName(current) ?? current;
                continue;
            }

            var next = Path.Combine(current, segment);
            if (new DirectoryInfo(Literal(next)).LinkTarget is not { } target)
            {
                current = next;
                continue;
            }

            if (++links > MaxLinks)
            {
                return null;
            }

            if (Path.IsPathRooted(target))
            {
                current = Path.GetPathRoot(Path.GetFullPath(target, current))!;
                target = target[Path.GetPathRoot(target)!.Length..];
            }

            foreach (var part in target.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Reverse())
            {
                pending.Push(part);
            }
        }

        return current;
    }

    private static string ResolveFinal(string path)
    {
        var info = new DirectoryInfo(path);
        return info.Exists && info.LinkTarget is not null
            ? info.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? path
            : path;
    }

    private static bool IsInside(string root, string path)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, comparison) || string.Equals(path, root, comparison);
    }

    private static InvalidRepositoryPathException Invalid(string path, string reason) =>
        new($"The path '{path}' is not allowed: {reason}.");

    [GeneratedRegex("^[A-Za-z]:", RegexOptions.CultureInvariant)]
    private static partial Regex DrivePrefix();

    [GeneratedRegex(@"^git~\d+$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex GitShortName();
}
