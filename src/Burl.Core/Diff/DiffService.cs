using System.Text;
using Burl.Core.Content;
using Burl.Core.Git;
using Burl.Core.Models;
using Burl.Core.Parsing;
using Burl.Core.Repositories;

namespace Burl.Core.Diff;

/// <summary>Hunk ranges between two versions of a file, always computed by git (4.9).</summary>
public static class DiffService
{
    /// <summary>What Burl uses when <c>diff.algorithm</c> is unset or unknown.</summary>
    internal const string DefaultAlgorithm = "histogram";

    private const string AlgorithmKey = "diff.algorithm";

    private static readonly HashSet<string> Algorithms = new(StringComparer.Ordinal) { "myers", "minimal", "patience", "histogram" };

    /// <param name="repository">The open repository.</param>
    /// <param name="from">The old side.</param>
    /// <param name="to">The new side.</param>
    /// <param name="path">Path on the new side.</param>
    /// <param name="oldPath">Path on the old side of a rename; <see langword="null"/> when unchanged.</param>
    /// <param name="whitespace">Which whitespace changes to ignore.</param>
    /// <param name="cancellationToken">Cancels git.</param>
    /// <exception cref="ArgumentException">The two sides cannot be compared (the same side twice).</exception>
    /// <exception cref="InvalidRepositoryPathException">A path is not allowed.</exception>
    public static async Task<FileHunks> GetHunksAsync(
        RepositoryContext repository,
        FileSide from,
        FileSide to,
        string path,
        string? oldPath,
        WhitespaceMode whitespace,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        path = RepositoryPath.Validate(path);
        oldPath = oldPath is null ? null : RepositoryPath.Validate(oldPath);
        if (repository.IsBare && (from.Kind != FileSideKind.Revision || to.Kind != FileSideKind.Revision))
        {
            throw new ArgumentException("A bare repository has no working tree or index to compare.");
        }

        List<string> arguments = [.. WhitespaceArguments(whitespace)];
        arguments.Add(oldPath is null || oldPath == path ? "--no-renames" : "-M");
        arguments.AddRange(SideArguments(from, to));
        arguments.Add("--");
        if (oldPath is not null && oldPath != path)
        {
            arguments.Add(oldPath);
        }

        arguments.Add(path);

        async Task<FileHunks> CompareAsync(string algorithm)
        {
            var result = await HistogramLimit.RunAsync(
                algorithm,
                (used, token) => repository.Runner.RunAsync(repository.Request(["diff", "-U0", "--no-color", "--diff-algorithm=" + used, .. arguments]), token),
                cancellationToken);
            return HunkParser.Parse(result.StandardOutput.Span);
        }

        return repository.IsRemote
            ? await CompareAsync(repository.DiffAlgorithm)
            : await WithAlgorithmAsync(repository.Runner, repository.CommandDirectory, repository.DiffAlgorithm, CompareAsync, cancellationToken);
    }

    /// <summary>
    /// Compares with the <c>diff.algorithm</c> that applies in a directory. The comparison does not wait for the answer
    /// but starts with the likely one, and runs again in the rare case that it is another.
    /// </summary>
    internal static async Task<FileHunks> WithAlgorithmAsync(
        IGitRunner runner,
        string directory,
        string likely,
        Func<string, Task<FileHunks>> compare,
        CancellationToken cancellationToken)
    {
        var configured = GetAlgorithmAsync(runner, directory, cancellationToken);
        var hunks = compare(likely);
        await Task.WhenAll(configured, hunks);
        return configured.Result == likely ? hunks.Result : await compare(configured.Result);
    }

    /// <summary>The files that differ between two sides, with renames detected; untracked files are not included.</summary>
    /// <param name="repository">The open repository.</param>
    /// <param name="from">The old side.</param>
    /// <param name="to">The new side.</param>
    /// <param name="paths">Limit to these repository-relative paths (files or directories); empty for all.</param>
    /// <param name="cancellationToken">Cancels git.</param>
    /// <exception cref="ArgumentException">The two sides cannot be compared.</exception>
    /// <exception cref="InvalidRepositoryPathException">A path is not allowed.</exception>
    public static async Task<IReadOnlyList<ChangedFile>> GetChangedFilesAsync(
        RepositoryContext repository,
        FileSide from,
        FileSide to,
        IReadOnlyList<string> paths,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(paths);
        var validated = paths.Select(RepositoryPath.Validate).ToList();
        if (repository.IsBare && (from.Kind != FileSideKind.Revision || to.Kind != FileSideKind.Revision))
        {
            throw new ArgumentException("A bare repository has no working tree or index to compare.");
        }

        var files = new List<ChangedFile>();
        foreach (var batch in validated.Count == 0 ? [[]] : PathBatches.Split(validated))
        {
            var result = await repository.Runner.RunAsync(
                repository.Request(["diff", "--name-status", "-z", "-M", .. SideArguments(from, to), "--", .. batch]),
                cancellationToken);
            var listed = NameStatusParser.Parse(result.StandardOutput.Span);
            files.AddRange(
                from.Kind == FileSideKind.WorkingTree || to.Kind == FileSideKind.WorkingTree
                    ? await WithoutEqualContentAsync(repository, listed, from.Revision ?? to.Revision, batch, cancellationToken)
                    : listed);
        }

        return [.. files.DistinctBy(file => file.Path, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Drops the working-tree files that did not change. Without <c>diff.autoRefreshIndex</c>, <c>git diff --name-status</c>
    /// lists every file whose time, inode or owner differs from the index as modified and does not read it.
    /// <c>git status</c> does: a file it finds equal to the index differs from a revision only when its index entry does.
    /// </summary>
    private static async Task<IReadOnlyList<ChangedFile>> WithoutEqualContentAsync(
        RepositoryContext repository,
        IReadOnlyList<ChangedFile> listed,
        string? revision,
        IReadOnlyList<string> paths,
        CancellationToken cancellationToken)
    {
        if (!listed.Any(file => file.Type == ChangeType.Modified))
        {
            return listed;
        }

        var status = repository.Runner.RunAsync(
            repository.Request(["status", "--porcelain=v2", "-z", "--untracked-files=no", "--no-renames", "--", .. paths]),
            cancellationToken);
        var staged = revision is null
            ? Task.FromResult<IReadOnlyList<ChangedFile>>([])
            : ListStagedAsync(repository, revision, paths, cancellationToken);
        await Task.WhenAll(status, staged);

        var changed = StatusParser.Parse(status.Result.StandardOutput.Span).Entries
            .Where(entry => entry.Kind == StatusEntryKind.Unmerged || entry.Worktree != FileChange.Unmodified)
            .Select(entry => entry.Path)
            .Concat(staged.Result.Select(file => file.Path))
            .ToHashSet(StringComparer.Ordinal);
        return [.. listed.Where(file => file.Type != ChangeType.Modified || changed.Contains(file.Path))];
    }

    /// <summary>The files whose index entry differs from a revision.</summary>
    private static async Task<IReadOnlyList<ChangedFile>> ListStagedAsync(
        RepositoryContext repository,
        string revision,
        IReadOnlyList<string> paths,
        CancellationToken cancellationToken)
    {
        var result = await repository.Runner.RunAsync(
            repository.Request(["diff", "--cached", "--name-status", "-z", "--no-renames", revision, "--", .. paths]),
            cancellationToken);
        return NameStatusParser.Parse(result.StandardOutput.Span);
    }

    /// <summary>The user's <c>diff.algorithm</c>, histogram when unset or unknown.</summary>
    public static Task<string> GetAlgorithmAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return GetAlgorithmAsync(repository.Runner, repository.CommandDirectory, cancellationToken);
    }

    /// <summary>The <c>diff.algorithm</c> that applies in a directory, histogram when unset or unknown.</summary>
    internal static async Task<string> GetAlgorithmAsync(IGitRunner runner, string directory, CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync(
            new GitRequest(directory, "config", "--get", AlgorithmKey) { SuccessExitCodes = new HashSet<int> { 0, 1 } },
            cancellationToken);
        return Algorithm(Encoding.UTF8.GetString(result.StandardOutput.Span));
    }

    /// <summary>The <c>diff.algorithm</c> of a config, histogram when unset or unknown.</summary>
    internal static string Algorithm(IReadOnlyList<ConfigEntry> config) =>
        Algorithm(config.LastOrDefault(entry => entry.Key == AlgorithmKey)?.Value);

    private static string Algorithm(string? configured)
    {
        var name = configured?.Trim().ToLowerInvariant() ?? string.Empty;
        return name == "default" ? "myers" : Algorithms.Contains(name) ? name : DefaultAlgorithm;
    }

    public static IReadOnlyList<string> WhitespaceArguments(WhitespaceMode mode) => mode switch
    {
        WhitespaceMode.None => [],
        WhitespaceMode.IgnoreAtLineEnd => ["--ignore-space-at-eol"],
        WhitespaceMode.IgnoreAll => ["-w"],
        WhitespaceMode.IgnoreAllAndBlankLines => ["-w", "--ignore-blank-lines"],
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null),
    };

    /// <summary>
    /// git compares index→working tree, revision→index, revision→working tree and revision→revision; the other
    /// directions are the same comparisons reversed (<c>-R</c>). The common ancestor of a conflict is compared with the
    /// working tree only.
    /// </summary>
    public static IReadOnlyList<string> SideArguments(FileSide from, FileSide to)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        return (from.Kind, to.Kind) switch
        {
            (FileSideKind.Index, FileSideKind.WorkingTree) => [],
            (FileSideKind.ConflictBase, FileSideKind.WorkingTree) => ["--base"],
            (FileSideKind.Revision, FileSideKind.Index) => ["--cached", from.Revision!],
            (FileSideKind.Revision, FileSideKind.WorkingTree) => [from.Revision!],
            (FileSideKind.Revision, FileSideKind.Revision) => [from.Revision!, to.Revision!],
            (FileSideKind.WorkingTree, FileSideKind.Index) => ["-R"],
            (FileSideKind.Index, FileSideKind.Revision) => ["-R", "--cached", to.Revision!],
            (FileSideKind.WorkingTree, FileSideKind.Revision) => ["-R", to.Revision!],
            _ => throw new ArgumentException($"Cannot compare {from.Kind} with {to.Kind}."),
        };
    }
}
