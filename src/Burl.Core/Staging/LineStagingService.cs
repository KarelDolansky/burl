using Burl.Core.Content;
using Burl.Core.Diff;
using Burl.Core.Git;
using Burl.Core.Parsing;
using Burl.Core.Repositories;
using Burl.Core.Writing;

namespace Burl.Core.Staging;

/// <summary>Lines of one file's diff the user selected.</summary>
/// <param name="Hunks">The hunks the user saw (from <see cref="DiffService.GetHunksAsync"/> without ignoring whitespace).</param>
/// <param name="Removed">Selected removed lines, numbered on the old side.</param>
/// <param name="Added">Selected added lines, numbered on the new side.</param>
public sealed record LineSelection(IReadOnlyList<Hunk> Hunks, IReadOnlyList<int> Removed, IReadOnlyList<int> Added);

/// <summary>Stages and unstages single changes or lines of a file (<c>git apply --cached</c> of a patch git printed).</summary>
public static class LineStagingService
{
    /// <summary>Stages the selected lines of the file's working-tree changes; the rest stays unstaged.</summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">A repository with a working tree.</param>
    /// <param name="path">The file.</param>
    /// <param name="selection">The lines, in the diff the user saw.</param>
    /// <param name="cancellationToken">Cancels the write until it starts.</param>
    /// <exception cref="DiffChangedException">The diff changed since the user saw it.</exception>
    /// <exception cref="LinesNotAppliedException">git could not apply the selected lines.</exception>
    /// <exception cref="StagedOtherwiseException">git would store the file as something else (<see cref="UnstorableFiles"/>); nothing is staged.</exception>
    /// <exception cref="ArgumentException">Nothing is selected, a selected line is not a change, or the file can only be staged whole.</exception>
    /// <exception cref="InvalidRepositoryPathException">The path is not allowed.</exception>
    /// <exception cref="UnsupportedRepositoryException">The repository is bare.</exception>
    public static Task StageLinesAsync(RepositoryWriter writer, RepositoryContext repository, string path, LineSelection selection, CancellationToken cancellationToken) =>
        RunAsync(writer, repository, path, selection, LineStagingDirection.Stage, cancellationToken);

    /// <summary>Puts the selected lines of the file's staged changes back to HEAD; the working tree stays.</summary>
    /// <inheritdoc cref="StageLinesAsync"/>
    /// <exception cref="FilesInTheWayException">The file was deleted after it was staged, and the lines would be nowhere.</exception>
    public static Task UnstageLinesAsync(RepositoryWriter writer, RepositoryContext repository, string path, LineSelection selection, CancellationToken cancellationToken) =>
        RunAsync(writer, repository, path, selection, LineStagingDirection.Unstage, cancellationToken);

    private static Task RunAsync(
        RepositoryWriter writer,
        RepositoryContext repository,
        string path,
        LineSelection selection,
        LineStagingDirection direction,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(selection);
        StagingService.EnsureWorkingTree(repository);
        path = RepositoryPath.Validate(path);

        return writer.RunAsync(
            repository,
            async (session, token) =>
            {
                if (direction == LineStagingDirection.Stage && await repository.UnstorableFiles.FindAsync(session, [path], token) is { Paths.Count: > 0 } leftOut)
                {
                    throw new StagedOtherwiseException([], [], leftOut);
                }

                if (direction == LineStagingDirection.Unstage)
                {
                    await FilesInTheWay.EnsureNoneIsOnlyStagedAsync(session, [path], token);
                }

                var algorithm = await DiffService.GetAlgorithmAsync(repository, token);
                string[] sides = direction == LineStagingDirection.Unstage ? ["--cached"] : [];
                var output = await HistogramLimit.RunAsync(
                    algorithm,
                    (used, stop) => session.ReadAsync(["diff", "-U0", "--no-color", "--diff-algorithm=" + used, "--no-renames", .. sides, "--", path], stop),
                    token);
                if (LfsPointerParser.IsInDiff(output.StandardOutput.Span))
                {
                    throw new ArgumentException($"'{path}' is stored by Git LFS, so only the whole file can be staged.");
                }

                var patch = LinePatch.Build(output.StandardOutput.Span, selection.Hunks, selection.Removed, selection.Added, direction)
                    ?? throw new ArgumentException("No changed line is selected.");

                string[] apply = direction == LineStagingDirection.Stage
                    ? ["apply", "--cached", "--unidiff-zero", "--whitespace=nowarn", "-"]
                    : ["apply", "--cached", "--unidiff-zero", "--whitespace=nowarn", "--reverse", "-"];
                using var input = new MemoryStream(patch);
                try
                {
                    await session.RunAsync(apply, new WriteInput(input, null), token);
                }
                catch (GitCommandFailedException failed)
                {
                    throw new LinesNotAppliedException(failed);
                }
            },
            cancellationToken);
    }
}

/// <summary>git could not apply the patch of the selected lines (for example lines next to a missing final newline).</summary>
public sealed class LinesNotAppliedException(GitCommandFailedException inner)
    : Exception("git could not apply the selected lines alone. Select the whole change, or stage the whole file.", inner)
{
    public string StandardError => inner.StandardError;
}
