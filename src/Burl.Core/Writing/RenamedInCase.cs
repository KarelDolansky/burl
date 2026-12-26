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
    /// <param name="session">The write.</param>
    /// <param name="names">Files of the working tree; those with exactly that name in the index are not among the result.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    public static async Task<IReadOnlyList<RenamedInCaseFile>> FindAsync(WriteSession session, IEnumerable<string> names, CancellationToken cancellationToken)
    {
        var workingTree = session.Repository.CommandDirectory;
        if (!UnstorableFiles.IgnoresCase(workingTree))
        {
            return [];
        }

        var unknown = names.Where(name => !session.IgnoresCase || !Ascii.IsValid(name)).ToHashSet(StringComparer.Ordinal);
        if (unknown.Count == 0)
        {
            return [];
        }

        var index = await session.ReadAsync(["ls-files", "-z"], cancellationToken);
        var similar = unknown.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tracked = Encoding.UTF8.GetString(index.StandardOutput.Span).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(similar.Contains)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        unknown.ExceptWith(tracked);
        var byName = tracked.ToLookup(name => name, StringComparer.OrdinalIgnoreCase);
        return [.. unknown
            .Order(StringComparer.Ordinal)
            .Select(name => (Name: name, Tracked: byName[name].FirstOrDefault(other => IsSameFile(workingTree, name, other))))
            .Where(file => file.Tracked is not null)
            .Select(file => new RenamedInCaseFile(file.Name, file.Tracked!))];
    }

    private static bool IsSameFile(string workingTree, string name, string tracked) =>
        FileType.Of(Path.Combine(workingTree, tracked)) != FileKind.Missing && UnstorableFiles.IsSameFile(workingTree, name, tracked);
}
