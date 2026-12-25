using Burl.Core.Models;
using Burl.Core.Repositories;

namespace Burl.Core.Staging;

/// <summary>
/// Finds out whether the paths to stage or unstage are all changes there are. git compares each path it is given with
/// each index entry, which takes 10 s for 30,000 of them; a command on <see cref="Paths"/> does the same in under a second.
/// </summary>
internal static class EveryChange
{
    /// <summary>Fewer paths are quicker for git than the status that this needs.</summary>
    private const int ManyPaths = 1_000;

    /// <summary>The top level of the working tree, where Burl runs git: every path in it.</summary>
    public static readonly IReadOnlyList<string> Paths = ["."];

    /// <summary>The command that stages exactly <paramref name="paths"/> when it runs on <see cref="Paths"/>, if there is one.</summary>
    public static async Task<IReadOnlyList<string>?> StageCommandAsync(RepositoryContext repository, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        if (await ReadChangesAsync(repository, paths, cancellationToken) is not { } changes)
        {
            return null;
        }

        var selected = paths.ToHashSet(StringComparer.Ordinal);
        var unstaged = changes.Where(change => change.Worktree != FileChange.Unmodified).SelectMany(PathsOf).ToList();
        if (selected.SetEquals(unstaged))
        {
            return ["add", "--update"];
        }

        var untracked = changes.Where(change => change.Kind == StatusEntryKind.Untracked).Select(change => change.Path.TrimEnd('/'));
        return selected.SetEquals(unstaged.Concat(untracked)) ? ["add", "--all"] : null;
    }

    /// <summary>
    /// Whether <paramref name="paths"/> are all that is staged. Files that are only marked to be added
    /// (<c>git add --intent-to-add</c>) are not staged, but unstaging everything would drop their marks.
    /// </summary>
    public static async Task<bool> IsStagedAsync(RepositoryContext repository, IReadOnlyList<string> paths, CancellationToken cancellationToken) =>
        await ReadChangesAsync(repository, paths, cancellationToken) is { } changes
        && !changes.Any(change => change.Worktree is FileChange.Added or FileChange.Renamed or FileChange.Copied)
        && paths.ToHashSet(StringComparer.Ordinal).SetEquals(
            changes.Where(change => change.Index != FileChange.Unmodified).SelectMany(PathsOf));

    /// <summary>
    /// The changes, or null when the paths are few or when a command on everything would do more or less than one on the
    /// paths: it would take conflicts along, and git leaves out files outside of a sparse checkout without an error.
    /// </summary>
    private static async Task<IReadOnlyList<StatusEntry>?> ReadChangesAsync(RepositoryContext repository, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        if (paths.Count < ManyPaths || File.Exists(Path.Combine(repository.GitDirectory, "info", "sparse-checkout")))
        {
            return null;
        }

        var status = await StatusService.GetStatusAsync(repository, cancellationToken);
        return status.Entries.Any(entry => entry.Kind == StatusEntryKind.Unmerged) ? null : status.Entries;
    }

    private static IEnumerable<string> PathsOf(StatusEntry change) =>
        change.OriginalPath is { } original && (change.Index == FileChange.Renamed || change.Worktree == FileChange.Renamed) ? [change.Path, original] : [change.Path];
}
