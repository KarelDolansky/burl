using System.Text;
using Burl.Core.Git;
using Burl.Core.Repositories;
using Burl.Core.Storage;
using Burl.Core.Submodules;
using Burl.Core.Writing;

namespace Burl.Core.Staging;

/// <summary>Stages and unstages whole paths.</summary>
public static class StagingService
{
    /// <summary>What git says since the version that has <c>add --sparse</c> (2.34, stable in the C locale); older ones do not refuse.</summary>
    private const string OutsideSparseCheckout = "outside of your sparse-checkout definition";

    /// <summary>
    /// Stages the paths as they are in the working tree, including deletions and both sides of a rename. A path that is
    /// neither in the working tree nor in the index any more is left out: there is nothing of it to stage. So is one that git
    /// would store as something else (<see cref="UnstorableFiles"/>).
    /// </summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">A repository with a working tree.</param>
    /// <param name="paths">Repository-relative files or directories (a trailing <c>/</c> names a directory).</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <exception cref="InvalidRepositoryPathException">A path is not allowed.</exception>
    /// <exception cref="UnsupportedRepositoryException">The repository is bare.</exception>
    /// <exception cref="FilesInTheWayException">git would drop another staged file that the folder does not have any more; nothing is staged.</exception>
    /// <exception cref="StagedOtherwiseException">Some paths are not staged as they are in the working tree, or not at all; the others are.</exception>
    public static Task StageAsync(RepositoryWriter writer, RepositoryContext repository, IReadOnlyList<string> paths, CancellationToken cancellationToken) =>
        RunAsync(
            writer,
            repository,
            paths,
            async (session, validated, token) =>
            {
                var unstorable = session.Repository.UnstorableFiles;
                var leftOut = await unstorable.FindAsync(session, validated, token);
                IReadOnlyList<string> staged = [.. validated.Except(leftOut.Paths, StringComparer.Ordinal)];
                await FilesInTheWay.EnsureNoneIsReplacedInIndexAsync(session, staged, token);
                var added = await StageExistingAsync(session, staged, token);
                await StageSubmodulesAsync(session, staged, token);
                await unstorable.StayKnownAsync(session, staged, token);
                await StagedOtherwise.EnsureNoneAsync(session, added, leftOut, token);
            },
            cancellationToken);

    /// <summary>Puts the index entries of the paths back to HEAD (removes them before the first commit); HEAD stays.</summary>
    /// <inheritdoc cref="StageAsync"/>
    /// <exception cref="FilesInTheWayException">A file was deleted after it was staged, and what is staged would be nowhere.</exception>
    /// <exception cref="HeadUnreadableException">git cannot read HEAD, and would remove the entries as before the first commit.</exception>
    public static Task UnstageAsync(RepositoryWriter writer, RepositoryContext repository, IReadOnlyList<string> paths, CancellationToken cancellationToken) =>
        RunAsync(writer, repository, paths, UnstageAsync, cancellationToken);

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

        return [.. paths.Select(RepositoryPath.ValidateDirectory).Distinct(StringComparer.Ordinal)];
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
        IReadOnlyList<string> paths,
        Func<WriteSession, IReadOnlyList<string>, CancellationToken, Task> write,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        EnsureWorkingTree(repository);
        var validated = ValidatePaths(paths);
        return writer.RunAsync(repository, (session, token) => write(session, validated, token), cancellationToken);
    }

    private static async Task UnstageAsync(WriteSession session, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        await FilesInTheWay.EnsureNoneIsOnlyStagedAsync(session, paths, cancellationToken);
        await session.RunOnPathsAsync(
            ["reset", "--quiet"],
            await EveryChange.IsStagedAsync(session.Repository, paths, cancellationToken) ? EveryChange.Paths : paths,
            cancellationToken);
    }

    /// <summary>
    /// git stages none of the paths when one of them is gone, so it runs again with those that are left. It refuses files
    /// outside of a sparse checkout, because it may remove them later; the user chose the files that the status shows, and
    /// a conflict in one could not be resolved otherwise.
    /// </summary>
    /// <returns>What git wrote to its standard error.</returns>
    private static async Task<string> StageExistingAsync(WriteSession session, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        var input = WriteInput.None with { WritesManyObjects = paths.Count >= DiskFlush.ManyFiles };
        if (await EveryChange.StageCommandAsync(session.Repository, paths, cancellationToken) is { } stageEverything)
        {
            try
            {
                return (await session.RunOnPathsAsync(stageEverything, EveryChange.Paths, input, cancellationToken)).StandardError;
            }
            catch (GitCommandFailedException)
            {
                // The paths one by one say which of them git does not take.
            }
        }

        IReadOnlyList<string> command = ["add", "--all"];
        while (paths.Count > 0)
        {
            try
            {
                return (await session.RunOnPathsAsync(command, paths, input, cancellationToken)).StandardError;
            }
            catch (GitCommandFailedException failed) when (command.Count == 2 && failed.StandardError.Contains(OutsideSparseCheckout, StringComparison.Ordinal))
            {
                command = ["add", "--all", "--sparse"];
            }
            catch (GitCommandFailedException)
            {
                var existing = await ReadExistingAsync(session, paths, cancellationToken);
                if (existing.Count == paths.Count)
                {
                    throw;
                }

                paths = existing;
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// Since 2.54 git leaves out submodules with <c>ignore = all</c> in <c>.gitmodules</c>, with no more than a hint, unless
    /// it is forced; the user chose them, because the status shows them. Only submodules are forced: ignored files would
    /// be added too.
    /// </summary>
    private static async Task StageSubmodulesAsync(WriteSession session, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        var workingTree = session.Repository.CommandDirectory;
        if (!File.Exists(Path.Combine(workingTree, ".gitmodules")))
        {
            return;
        }

        var submodules = new List<string>();
        foreach (var batch in PathBatches.Split([.. paths.Where(path => Directory.Exists(Path.Combine(workingTree, path)))]))
        {
            var entries = await session.ReadAsync(["ls-files", "--stage", "-z", "--", .. batch], cancellationToken);
            submodules.AddRange(SubmoduleService.ParseSubmodules(entries.StandardOutput.Span).Select(submodule => submodule.Path));
        }

        if (submodules.Count > 0)
        {
            await session.RunOnPathsAsync(["add", "--all", "--force"], submodules, cancellationToken);
        }
    }

    /// <summary>Those of the paths that name something in the index or in the working tree.</summary>
    private static async Task<IReadOnlyList<string>> ReadExistingAsync(WriteSession session, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var batch in PathBatches.Split(paths))
        {
            var files = await session.ReadAsync(["ls-files", "--cached", "--others", "-z", "--", .. batch], cancellationToken);
            foreach (var file in Encoding.UTF8.GetString(files.StandardOutput.Span).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                found.Add(file);
                found.UnionWith(RepositoryPath.DirectoriesOf(file));
            }
        }

        return [.. paths.Where(found.Contains)];
    }
}
