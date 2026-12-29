namespace Burl.Core.Repair;

/// <summary>What a commit says about its files and about the one before it.</summary>
/// <param name="Tree">The root directory.</param>
/// <param name="Parent">The first parent; <see langword="null"/> for a first commit.</param>
internal sealed record CommitHeaders(string Tree, string? Parent)
{
    private const string TreeHeader = "tree ";
    private const string ParentHeader = "parent ";

    /// <summary>How far back a commit is looked for that can be read.</summary>
    private const int MaxBefore = 32;

    /// <param name="content">The commit, each byte as one character.</param>
    public static CommitHeaders Parse(string content)
    {
        var lines = content.Split('\n', 3);
        return new CommitHeaders(
            lines[0][TreeHeader.Length..],
            lines[1].StartsWith(ParentHeader, StringComparison.Ordinal) ? lines[1][ParentHeader.Length..] : null);
    }

    /// <summary>
    /// The root directories of a commit and of those before it, the nearest first. What comes before a first commit is the
    /// empty directory. They end at a commit that cannot be read.
    /// </summary>
    /// <param name="commit">The commit; <see langword="null"/> for what comes before a first one.</param>
    /// <param name="idLength">The number of characters of an id.</param>
    /// <param name="readAsync">Reads a commit, each byte as one character; <see langword="null"/> when it cannot be read.</param>
    public static async IAsyncEnumerable<string> TreesFromAsync(string? commit, int idLength, Func<string, Task<string?>> readAsync)
    {
        for (var count = 0; count < MaxBefore; count++)
        {
            if (commit is null)
            {
                yield return IndexTrees.EmptyOf(idLength);
                yield break;
            }

            if (await readAsync(commit) is not { } content)
            {
                yield break;
            }

            (var tree, commit) = Parse(content);
            yield return tree;
        }
    }
}
