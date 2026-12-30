using Burl.Core.Repositories;

namespace Burl.Core.Writing;

/// <summary>One of the merges a write consists of: git applies what changed between two commits to the current files.</summary>
/// <param name="From">The commit before the changes; null when there is none.</param>
/// <param name="To">The commit with the changes; null for the first commit taken back.</param>
/// <param name="Changes">What changed.</param>
internal sealed record MergeStep(string? From, string? To, TreeChanges Changes);

/// <summary>
/// Finds files in the way at paths that no commit has: when one side of a merge renamed a directory, git moves a file that
/// the other side added to the old directory into the new one. Every directory whose files changed on any side counts as
/// the new one, because which one git takes depends on how similar the files are.
/// </summary>
/// <param name="start">The commit the merges start from; null for an empty one.</param>
/// <param name="steps">The merges.</param>
internal sealed class RenamedDirectories(string? start, IReadOnlyList<MergeStep> steps)
{
    private readonly Dictionary<(string Commit, string Directory), bool> _known = [];

    /// <summary>A file that exists where git may move an added one.</summary>
    /// <param name="Path">What exists.</param>
    /// <param name="Directory">The directory the file was added to.</param>
    /// <param name="Step">The merge that adds the file; null when the current files have it already.</param>
    public sealed record Candidate(string Path, string Directory, MergeStep? Step);

    /// <summary>What exists, tracked or not, at the paths git may use. <see cref="CanBeMovedAsync"/> says whether it can come to that.</summary>
    public async Task<IReadOnlyList<Candidate>> FindAsync(WriteSession session, CancellationToken cancellationToken)
    {
        var changes = steps.Select(step => step.Changes).ToList();
        var added = steps.SelectMany(step => step.Changes.Added.Select(file => (File: file, Step: (MergeStep?)step))).ToList();
        if (start is not null)
        {
            var ends = steps.Select(step => step.To).Append(start).ToHashSet();
            foreach (var from in steps.Select(step => step.From).OfType<string>().Distinct().Where(from => !ends.Contains(from)))
            {
                var current = await TreeChanges.BetweenAsync(session, from, start, cancellationToken);
                changes.Add(current);
                added.AddRange(current.Added.Select(file => (file, (MergeStep?)null)));
            }
        }

        if (changes.All(change => change.Deleted.Count == 0))
        {
            return [];
        }

        var origins = added
            .SelectMany(item => RepositoryPath.DirectoriesOf(item.File).Select(directory => (item.Step, Directory: directory, Remainder: item.File[(directory.Length + 1)..])))
            .ToLookup(origin => origin.Remainder.Split('/', 2)[0], StringComparer.OrdinalIgnoreCase);
        var targets = changes.SelectMany(change => change.Added.Concat(change.Deleted)).SelectMany(RepositoryPath.DirectoriesOf).Append("").ToHashSet(StringComparer.Ordinal);
        var workingTree = session.Repository.WorkingTree!;
        return
        [
            .. from target in targets
               from name in NamesIn(Path.Combine(workingTree, target))
               from origin in origins[name]
               where origin.Directory != target
               let path = FilesInTheWay.Find(workingTree, target.Length == 0 ? origin.Remainder : $"{target}/{origin.Remainder}")
               where path is not null
               select new Candidate(path, origin.Directory, origin.Step),
        ];
    }

    /// <summary>Whether the directory is there before a merge and can be gone on its other side.</summary>
    public async Task<bool> CanBeMovedAsync(WriteSession session, Candidate candidate, CancellationToken cancellationToken)
    {
        var directory = candidate.Directory;
        if (directory.AsSpan().IndexOfAny('\n', '\r') >= 0)
        {
            // The object reader cannot be asked for such a name.
            return true;
        }

        foreach (var step in steps)
        {
            if (await IsThereAsync(session, step.From, directory, cancellationToken) && !await IsThereAsync(session, step.To, directory, cancellationToken))
            {
                return true;
            }
        }

        if (candidate.Step is null || !await IsThereAsync(session, candidate.Step.From, directory, cancellationToken))
        {
            return false;
        }

        foreach (var commit in steps.SelectMany(step => (string?[])[step.From, step.To]).Append(start))
        {
            if (!await IsThereAsync(session, commit, directory, cancellationToken))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether a commit has the directory. The object reader cannot be asked for a name with a line break; it does not have that.</summary>
    internal static async Task<bool> HasAsync(WriteSession session, string commit, string directory, CancellationToken cancellationToken) =>
        directory.AsSpan().IndexOfAny('\n', '\r') < 0
        && (await session.Repository.Objects.GetInfoAsync($"{commit}:{directory}", cancellationToken))?.Type == "tree";

    private async Task<bool> IsThereAsync(WriteSession session, string? commit, string directory, CancellationToken cancellationToken)
    {
        if (commit is null)
        {
            return false;
        }

        if (!_known.TryGetValue((commit, directory), out var isThere))
        {
            _known[(commit, directory)] = isThere = await HasAsync(session, commit, directory, cancellationToken);
        }

        return isThere;
    }

    private static IEnumerable<string> NamesIn(string directory) =>
        Directory.Exists(directory)
            ? Directory.EnumerateFileSystemEntries(directory, "*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true }).Select(entry => Path.GetFileName(entry))
            : [];
}
