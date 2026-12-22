using Burl.Core.Repositories;
using Burl.Core.Writing;

namespace Burl.Core.Staging;

/// <summary>Stages and unstages whole paths.</summary>
public static class StagingService
{
    /// <summary>Stages the paths as they are in the working tree, including deletions and both sides of a rename.</summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">A repository with a working tree.</param>
    /// <param name="paths">Repository-relative files or directories (a trailing <c>/</c> names a directory).</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <exception cref="InvalidRepositoryPathException">A path is not allowed.</exception>
    /// <exception cref="UnsupportedRepositoryException">The repository is bare.</exception>
    public static Task StageAsync(RepositoryWriter writer, RepositoryContext repository, IReadOnlyList<string> paths, CancellationToken cancellationToken) =>
        RunAsync(writer, repository, ["add", "--all"], paths, cancellationToken);

    /// <summary>Puts the index entries of the paths back to HEAD (removes them before the first commit); HEAD stays.</summary>
    /// <inheritdoc cref="StageAsync"/>
    public static Task UnstageAsync(RepositoryWriter writer, RepositoryContext repository, IReadOnlyList<string> paths, CancellationToken cancellationToken) =>
        RunAsync(writer, repository, ["reset", "--quiet"], paths, cancellationToken);

    /// <summary>Validated paths for a command: at least one, a directory's trailing slash dropped.</summary>
    /// <exception cref="InvalidRepositoryPathException">A path is not allowed.</exception>
    /// <exception cref="ArgumentException">No path is given.</exception>
    public static IReadOnlyList<string> ValidatePaths(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0)
        {
            throw new ArgumentException("At least one path is needed.", nameof(paths));
        }

        return [.. paths.Select(path => RepositoryPath.Validate(path.EndsWith('/') ? path[..^1] : path)).Distinct(StringComparer.Ordinal)];
    }

    /// <exception cref="UnsupportedRepositoryException">The repository is bare.</exception>
    public static void EnsureWorkingTree(RepositoryContext repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (repository.IsBare)
        {
            throw new UnsupportedRepositoryException("A bare repository has no working tree or index to change.");
        }
    }

    private static Task RunAsync(
        RepositoryWriter writer,
        RepositoryContext repository,
        IReadOnlyList<string> command,
        IReadOnlyList<string> paths,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        EnsureWorkingTree(repository);
        var validated = ValidatePaths(paths);
        return writer.RunAsync(
            repository,
            async (session, token) =>
            {
                await session.RunAsync([.. command, "--", .. validated], token);
            },
            cancellationToken);
    }
}
