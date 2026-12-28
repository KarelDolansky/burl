using System.Text;
using Burl.Core.Content;

namespace Burl.Core.Writing;

/// <summary>A file that git tracks under a name in other letter case.</summary>
/// <param name="Path">Its name in the working tree, which git takes for a new file.</param>
/// <param name="Tracked">Its name in the index.</param>
public sealed record RenamedInCaseFile(string Path, string Tracked);

/// <summary>
/// Finds tracked files that were renamed only in letter case, on a disk that does not tell upper and lower case apart. git
/// finds such a file under its old name too, so it shows the new name as another file beside the old one, and would store,
/// stash or delete the one file as two. With <c>core.ignoreCase</c> it knows better, but only for the letters A to Z.
/// </summary>
internal static class RenamedInCase
{
    /// <summary>Finds untracked files that git also has under another name.</summary>
    /// <param name="session">The write.</param>
    /// <param name="names">Files of the working tree.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    public static Task<IReadOnlyList<RenamedInCaseFile>> FindUntrackedAsync(WriteSession session, IEnumerable<string> names, CancellationToken cancellationToken) =>
        FindAsync(session, names.Where(name => !IsKnown(session, name)), committed: [], cancellationToken);

    /// <summary>
    /// Checks that changes come back when git puts them aside. It writes the old name again then, and that is in the way of
    /// the new one, or stays in the index beside it. That happens with <c>core.ignoreCase</c> too.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="changes">What brings the working tree back to HEAD.</param>
    /// <param name="untracked">Untracked files that are put aside too.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="RenamedInCaseException">Some would not.</exception>
    public static async Task EnsureNoneAsync(WriteSession session, TreeChanges changes, IEnumerable<string> untracked, CancellationToken cancellationToken)
    {
        var names = changes.Deleted.Concat(untracked.Where(name => !IsKnown(session, name)));
        if (await FindAsync(session, names, changes.Written.Select(file => file.Path), cancellationToken) is { Count: > 0 } found)
        {
            throw new RenamedInCaseException(found, isStashKept: false);
        }
    }

    /// <summary>
    /// Checks a stash that is applied without what was staged: git adds the new files of the stash to the index, but does not
    /// delete there what the stash had deleted.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="stash">What the stash changes.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="RenamedInCaseException">The index would have a file under both names.</exception>
    public static async Task EnsureNoneWithoutIndexAsync(WriteSession session, TreeChanges stash, CancellationToken cancellationToken)
    {
        if (await FindAsync(session, stash.Added, committed: [], cancellationToken) is { Count: > 0 } found)
        {
            throw new RenamedInCaseException(found, isStashKept: true);
        }
    }

    private static bool IsKnown(WriteSession session, string name) => session.IgnoresCase && Ascii.IsValid(name);

    /// <param name="session">The write.</param>
    /// <param name="names">New names of files.</param>
    /// <param name="committed">Files that the last commit has, in addition to those of the index.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    private static async Task<IReadOnlyList<RenamedInCaseFile>> FindAsync(
        WriteSession session, IEnumerable<string> names, IEnumerable<string> committed, CancellationToken cancellationToken)
    {
        var workingTree = session.Repository.CommandDirectory;
        if (!UnstorableFiles.IgnoresCase(workingTree))
        {
            return [];
        }

        // git lists a repository inside of this one with a slash at the end.
        var wanted = names.Select(name => name.TrimEnd('/')).Distinct(StringComparer.Ordinal).ToList();
        if (wanted.Count == 0)
        {
            return [];
        }

        var index = await session.ReadAsync(["ls-files", "-z"], cancellationToken);
        var tracked = Encoding.UTF8.GetString(index.StandardOutput.Span).Split('\0', StringSplitOptions.RemoveEmptyEntries).Concat(committed);
        var similar = wanted.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var byName = tracked.Where(similar.Contains).Distinct(StringComparer.Ordinal).ToLookup(name => name, StringComparer.OrdinalIgnoreCase);
        return [.. wanted
            .Order(StringComparer.Ordinal)
            .Select(name => (Name: name, Tracked: byName[name].FirstOrDefault(other => other != name && IsSameFile(workingTree, name, other))))
            .Where(file => file.Tracked is not null)
            .Select(file => new RenamedInCaseFile(file.Name, file.Tracked!))];
    }

    private static bool IsSameFile(string workingTree, string name, string tracked) =>
        IsMissing(workingTree, name) == IsMissing(workingTree, tracked) && UnstorableFiles.IsSameFile(workingTree, name, tracked);

    private static bool IsMissing(string workingTree, string name) => FileType.Of(Path.Combine(workingTree, name)) == FileKind.Missing;
}

/// <summary>A file has a new name that the disk takes for the old one, and git would not bring it back from a stash as it was.</summary>
/// <param name="files">The files.</param>
/// <param name="isStashKept">A stash was not applied; otherwise none was made.</param>
public sealed class RenamedInCaseException(IReadOnlyList<RenamedInCaseFile> files, bool isStashKept)
    : Exception(isStashKept
        ? $"The stash was not applied and is still in the list. It has '{files[0].Path}', and the repository has '{files[0].Tracked}'. That is one file on this disk, and git would have it under both names, because it does not restore what was staged. Commit or discard your changes first, then apply the stash with its staged part."
        : $"Nothing was done: git would put your changes aside and could not bring them back as they are. '{files[0].Path}' is the file that the repository has as '{files[0].Tracked}', because this disk does not tell upper and lower case apart. Commit the new name first, or rename the file back.")
{
    /// <summary>The new names.</summary>
    public IReadOnlyList<string> Paths { get; } = [.. files.Select(file => file.Path)];

    /// <summary>A stash was not applied and is still in the list; otherwise no stash was made.</summary>
    public bool IsStashKept => isStashKept;
}
