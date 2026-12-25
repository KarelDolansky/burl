using System.Text;
using Burl.Core.Content;
using Burl.Core.Repositories;

namespace Burl.Core.Writing;

/// <summary>
/// Checked before every write that brings files of commits into the working tree. git refuses to overwrite an untracked
/// file, but takes an ignored one as expendable: it overwrites it without a word, and deletes it when the branch is left
/// again. Such a file is often the only copy, like a <c>.env</c> that was tracked once.
/// </summary>
internal static class FilesInTheWay
{
    private static readonly IReadOnlySet<int> NoneExitCodes = new HashSet<int> { 0, 1 };
    private static readonly IReadOnlySet<int> VerifyExitCodes = new HashSet<int> { 0, 1, 128 };

    /// <summary>
    /// Finds the files that abort and skip replace: they make the index and working tree match a commit whatever these
    /// hold. The caller copies the files first, because the way out of an operation should stay open.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="commit">The commit.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">A directory is in place of a file, or a file in place of a directory.</exception>
    public static async Task<IReadOnlyList<string>> OfResetAsync(WriteSession session, string commit, CancellationToken cancellationToken)
    {
        var written = await TreeChanges.NotInIndexAsync(session, commit, cancellationToken);
        var found = await FindAsync(session, written, renamed: null, cancellationToken);
        var others = found
            .Where(path => !written.Contains(new WrittenFile(path, IsSubmodule: false))
                || FileType.Of(Path.Combine(session.Repository.WorkingTree!, path)) is not (FileKind.Regular or FileKind.SymbolicLink))
            .ToList();
        return others.Count == 0 ? found : throw new FilesInTheWayException(others);
    }

    /// <summary>Checks a switch to a commit, which leaves alone what HEAD and the commit have in common, so also a file whose removal is staged.</summary>
    /// <param name="session">The write.</param>
    /// <param name="commit">The commit.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">Files that git does not track are in the way.</exception>
    public static async Task EnsureNoneForCheckoutAsync(WriteSession session, string commit, CancellationToken cancellationToken)
    {
        var files = await TreeChanges.NotInIndexAsync(session, commit, cancellationToken);
        if (files.Count > 0 && await ExistsAsync(session, "HEAD", cancellationToken))
        {
            files.IntersectWith((await TreeChanges.BetweenAsync(session, "HEAD", commit, cancellationToken)).Written);
        }

        await EnsureNoneAsync(session, files, renamed: null, cancellationToken);
    }

    /// <summary>Checks a merge or fast-forward: a file that only the current branch removed stays removed.</summary>
    /// <param name="session">The write.</param>
    /// <param name="commit">The merged commit.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">Files that git does not track are in the way.</exception>
    public static async Task EnsureNoneForMergeAsync(WriteSession session, string commit, CancellationToken cancellationToken)
    {
        var files = await TreeChanges.NotInIndexAsync(session, commit, cancellationToken);
        var bases = await ExistsAsync(session, "HEAD", cancellationToken) ? await MergeBasesAsync(session, "HEAD", commit, cancellationToken) : [];
        var steps = new List<MergeStep>();
        foreach (var common in bases)
        {
            steps.Add(new MergeStep(common, commit, await TreeChanges.BetweenAsync(session, common, commit, cancellationToken)));
        }

        if (steps.Count > 0)
        {
            files.IntersectWith(WrittenBy(steps));
        }

        await EnsureNoneAsync(session, files, new RenamedDirectories("HEAD", steps), cancellationToken);
    }

    /// <summary>Checks a stash, whose changes are merged into the working tree.</summary>
    /// <param name="session">The write.</param>
    /// <param name="stash">The commit of the stash.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">Files that git does not track are in the way.</exception>
    public static async Task EnsureNoneForStashAsync(WriteSession session, string stash, CancellationToken cancellationToken)
    {
        var before = stash + "^1";
        var step = new MergeStep(before, stash, await TreeChanges.BetweenAsync(session, before, stash, cancellationToken));
        await EnsureNoneAsync(session, step.Changes.Written, new RenamedDirectories("HEAD", [step]), cancellationToken);
    }

    /// <summary>Checks commits that are cherry-picked or reverted one after another.</summary>
    /// <param name="session">The write.</param>
    /// <param name="commits">The commits.</param>
    /// <param name="reverted">They are reverted.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">Files that git does not track are in the way.</exception>
    public static async Task EnsureNoneForCommitsAsync(WriteSession session, IReadOnlyList<string> commits, bool reverted, CancellationToken cancellationToken)
    {
        if (commits.Count > 0)
        {
            var steps = await TreeChanges.OfAsync(session, commits, reverted, cancellationToken);
            await EnsureNoneAsync(session, WrittenBy(steps), new RenamedDirectories("HEAD", steps), cancellationToken);
        }
    }

    /// <summary>Checks a rebase of the current branch.</summary>
    /// <param name="session">The write.</param>
    /// <param name="onto">Full id of the new base.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">Files that git does not track are in the way.</exception>
    public static async Task EnsureNoneForRebaseAsync(WriteSession session, string onto, CancellationToken cancellationToken)
    {
        if (!await ExistsAsync(session, "HEAD", cancellationToken))
        {
            await EnsureNoneAsync(session, await TreeChanges.NotInIndexAsync(session, onto, cancellationToken), renamed: null, cancellationToken);
            return;
        }

        if (await MergeBasesAsync(session, onto, "HEAD", cancellationToken) is [var common] && common == onto
            && (await session.ReadAsync(["rev-list", "--merges", "--max-count=1", $"{onto}..HEAD", "--"], cancellationToken)).StandardOutput.IsEmpty)
        {
            // The branch is there already, so git does nothing.
            return;
        }

        await EnsureNoneForHistoryEditAsync(session, onto, "HEAD", cancellationToken);
    }

    /// <summary>
    /// Checks a rebase that git does in any case: it checks out the base and then applies the commits one by one, so a
    /// file that one of them adds and a later one removes is written too.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="onto">The base; null for a rebase of all commits.</param>
    /// <param name="tip">The last commit that is applied.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">Files that git does not track are in the way.</exception>
    public static async Task EnsureNoneForHistoryEditAsync(WriteSession session, string? onto, string tip, CancellationToken cancellationToken)
    {
        var steps = await TreeChanges.OfRangeAsync(session, onto is null ? tip : $"{onto}..{tip}", cancellationToken);
        var files = WrittenBy(steps).ToHashSet();
        if (onto is not null)
        {
            files.UnionWith(await TreeChanges.NotInIndexAsync(session, onto, cancellationToken));
        }

        await EnsureNoneAsync(session, files, new RenamedDirectories(onto, steps), cancellationToken);
    }

    /// <summary>Checks the rest of a rebase in progress, whose base is checked out already.</summary>
    /// <param name="session">The write.</param>
    /// <param name="onto">The base.</param>
    /// <param name="tip">The last commit that is applied.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesInTheWayException">Files that git does not track are in the way.</exception>
    public static async Task EnsureNoneForRestOfRebaseAsync(WriteSession session, string onto, string tip, CancellationToken cancellationToken)
    {
        var steps = await TreeChanges.OfRangeAsync(session, $"{onto}..{tip}", cancellationToken);
        await EnsureNoneAsync(session, WrittenBy(steps), new RenamedDirectories("HEAD", steps), cancellationToken);
    }

    /// <summary>The file itself when it exists, or what stands in place of one of its directories.</summary>
    public static string? Find(string workingTree, string file)
    {
        foreach (var directory in RepositoryPath.DirectoriesOf(file))
        {
            switch (FileType.Of(Path.Combine(workingTree, directory)))
            {
                case FileKind.Missing:
                    return null;
                case FileKind.Directory:
                    break;
                default:
                    return directory;
            }
        }

        return FileType.Of(Path.Combine(workingTree, file)) == FileKind.Missing ? null : file;
    }

    private static IEnumerable<WrittenFile> WrittenBy(IEnumerable<MergeStep> steps) => steps.SelectMany(step => step.Changes.Written);

    private static async Task<IReadOnlyList<string>> MergeBasesAsync(WriteSession session, string one, string other, CancellationToken cancellationToken)
    {
        var result = await session.ReadAsync(["merge-base", "--all", one, other], NoneExitCodes, cancellationToken);
        return Encoding.ASCII.GetString(result.StandardOutput.Span).Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    private static async Task<bool> ExistsAsync(WriteSession session, string revision, CancellationToken cancellationToken) =>
        (await session.ReadAsync(["rev-parse", "--verify", "--quiet", revision + "^{commit}"], VerifyExitCodes, cancellationToken)).ExitCode == 0;

    private static async Task EnsureNoneAsync(WriteSession session, IEnumerable<WrittenFile> written, RenamedDirectories? renamed, CancellationToken cancellationToken)
    {
        if (await FindAsync(session, written, renamed, cancellationToken) is { Count: > 0 } found)
        {
            throw new FilesInTheWayException(found);
        }
    }

    /// <summary>What git does not track and stands at one of the paths, sorted.</summary>
    private static async Task<IReadOnlyList<string>> FindAsync(WriteSession session, IEnumerable<WrittenFile> written, RenamedDirectories? renamed, CancellationToken cancellationToken)
    {
        var workingTree = session.Repository.WorkingTree!;
        var existing = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in written)
        {
            if (Find(workingTree, file.Path) is { } path
                && !(file.IsSubmodule && path == file.Path && FileType.Of(Path.Combine(workingTree, path)) == FileKind.Directory))
            {
                existing.Add(path);
            }
        }

        var candidates = renamed is null ? [] : await renamed.FindAsync(session, cancellationToken);
        if (existing.Count == 0 && candidates.Count == 0)
        {
            return [];
        }

        var ignoreCase = await session.ReadAsync(["config", "--get", "core.ignorecase"], NoneExitCodes, cancellationToken);
        var isCaseIgnored = ignoreCase.ExitCode == 0 && RepositoryConfig.IsTrue(Encoding.UTF8.GetString(ignoreCase.StandardOutput.Span).Trim());
        var index = await session.ReadAsync(["ls-files", "-z"], cancellationToken);
        var tracked = Encoding.UTF8.GetString(index.StandardOutput.Span).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(isCaseIgnored ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        existing.RemoveWhere(IsTracked);
        foreach (var candidate in candidates.Where(candidate => !existing.Contains(candidate.Path) && !IsTracked(candidate.Path)))
        {
            if (await renamed!.CanBeMovedAsync(session, candidate, cancellationToken))
            {
                existing.Add(candidate.Path);
            }
        }

        return [.. existing.Order(StringComparer.Ordinal)];

        bool IsTracked(string path) => tracked.Contains(path) || IsDirectoryOfTrackedFiles(workingTree, path, tracked);
    }

    private static bool IsDirectoryOfTrackedFiles(string workingTree, string path, HashSet<string> tracked)
    {
        var location = Path.Combine(workingTree, path);
        try
        {
            return FileType.Of(location) == FileKind.Directory && FilesIn(new DirectoryInfo(location), path).All(tracked.Contains);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static IEnumerable<string> FilesIn(DirectoryInfo directory, string path) =>
        directory.EnumerateFileSystemInfos().SelectMany(entry => entry is DirectoryInfo { LinkTarget: null } child
            ? FilesIn(child, $"{path}/{entry.Name}")
            : [$"{path}/{entry.Name}"]);
}

/// <summary>git could overwrite or delete files that it does not track; nothing was done.</summary>
public sealed class FilesInTheWayException(IReadOnlyList<string> paths)
    : Exception($"Nothing was done: git could overwrite {Name(paths)}, which {(paths.Count == 1 ? "is" : "are")} in no commit. Move, rename or delete {(paths.Count == 1 ? "it" : "them")} first.")
{
    private const int NamedPaths = 5;

    public IReadOnlyList<string> Paths => paths;

    private static string Name(IReadOnlyList<string> paths)
    {
        var names = string.Join(", ", paths.Take(NamedPaths).Select(path => $"'{path}'"));
        return paths.Count > NamedPaths ? $"{names} and {paths.Count - NamedPaths} more" : names;
    }
}
