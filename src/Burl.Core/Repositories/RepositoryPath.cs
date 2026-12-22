using System.Text.RegularExpressions;

namespace Burl.Core.Repositories;

/// <summary>
/// Validates repository-relative paths from requests: forward slashes, no absolute or drive paths, no <c>.</c> or
/// <c>..</c> segments, nothing inside a <c>.git</c> directory (including the NTFS aliases git itself rejects:
/// <c>GIT~1</c>, trailing dots and spaces). A backslash separates directories on Windows; elsewhere it is an ordinary
/// character of a name.
/// </summary>
public static partial class RepositoryPath
{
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
        if (normalised.StartsWith('/') || DrivePrefix().IsMatch(normalised))
        {
            throw Invalid(path, "it is absolute");
        }

        foreach (var segment in normalised.Split('/'))
        {
            if (segment.Length == 0 || segment is "." or "..")
            {
                throw Invalid(path, "it has an empty, '.' or '..' segment");
            }

            var comparable = segment.TrimEnd('.', ' ');
            if (comparable.Equals(".git", StringComparison.OrdinalIgnoreCase) || GitShortName().IsMatch(comparable))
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

    /// <summary>
    /// The absolute location of a working-tree path, after checking that no directory on the way is a symlink that
    /// leads outside the working tree. The file itself may be a symlink: git shows a symlink's target, not its content.
    /// </summary>
    /// <exception cref="InvalidRepositoryPathException">The path is invalid or leaves the working tree.</exception>
    public static string ResolveInWorkingTree(string workingTree, string path)
    {
        var segments = Validate(path).Split('/');
        var root = ResolveFinal(Path.GetFullPath(workingTree));
        var current = root;
        for (var i = 0; i < segments.Length; i++)
        {
            current = Path.Combine(current, segments[i]);
            if (i < segments.Length - 1)
            {
                current = ResolveFinal(current);
                if (!IsInside(root, current))
                {
                    throw Invalid(path, "a directory on the way is a link that leads outside the working tree");
                }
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
