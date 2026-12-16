using Burl.Core.Repositories;

namespace Burl.Core.Watching;

/// <summary>The directories watched for one repository and the meaning of a changed path in them.</summary>
public sealed class WatchedLocations
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly string? _workingTree;
    private readonly string _gitDirectory;
    private readonly string _commonDirectory;

    private WatchedLocations(string? workingTree, string gitDirectory, string commonDirectory)
    {
        _workingTree = workingTree is null ? null : Normalise(workingTree);
        _gitDirectory = Normalise(gitDirectory);
        _commonDirectory = Normalise(commonDirectory);
        string[] candidates = [.. new[] { _workingTree, _gitDirectory, _commonDirectory }.OfType<string>()];
        Roots = [.. candidates
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .Where(root => !candidates.Any(other => IsInside(root, other)))];
    }

    /// <summary>Directories to watch recursively; none lies inside another.</summary>
    public IReadOnlyList<string> Roots { get; }

    /// <summary>The repository as named in logs.</summary>
    public string Display => _workingTree ?? _gitDirectory;

    public static WatchedLocations Of(RepositoryContext repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return Of(repository.WorkingTree, repository.GitDirectory, repository.CommonDirectory);
    }

    public static WatchedLocations Of(string? workingTree, string gitDirectory, string commonDirectory) =>
        new(workingTree, gitDirectory, commonDirectory);

    /// <summary>
    /// What a change of <paramref name="fullPath"/> means: a git-directory change, or a working-tree path (relative,
    /// with <c>/</c> separators) that counts once the ignore rules are checked.
    /// </summary>
    public (RepositoryChanges Changes, string? WorkingTreePath) Classify(string fullPath)
    {
        ArgumentNullException.ThrowIfNull(fullPath);
        if (Relative(fullPath, _gitDirectory) is { } inGitDirectory)
        {
            return (GitDirectoryChanges.Classify(inGitDirectory, sharedOnly: false), null);
        }

        if (Relative(fullPath, _commonDirectory) is { } inCommonDirectory)
        {
            return (GitDirectoryChanges.Classify(inCommonDirectory, sharedOnly: true), null);
        }

        if (_workingTree is not null && Relative(fullPath, _workingTree) is { Length: > 0 } inWorkingTree)
        {
            return (RepositoryChanges.None, inWorkingTree);
        }

        return (RepositoryChanges.None, null);
    }

    private static string Normalise(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    /// <summary>Whether <paramref name="path"/> lies strictly inside <paramref name="directory"/>.</summary>
    private static bool IsInside(string path, string directory) =>
        path.Length > directory.Length + 1
        && path.StartsWith(directory, PathComparison)
        && IsSeparator(path[directory.Length]);

    private static string? Relative(string fullPath, string directory)
    {
        var path = Path.TrimEndingDirectorySeparator(fullPath);
        if (string.Equals(path, directory, PathComparison))
        {
            return string.Empty;
        }

        return IsInside(path, directory) ? path[(directory.Length + 1)..].Replace(Path.DirectorySeparatorChar, '/') : null;
    }

    private static bool IsSeparator(char c) => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar;
}
