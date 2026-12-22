namespace Burl.Core.Git;

/// <summary>
/// Splits paths over several commands, for reads that take paths only as arguments: a Windows command line holds at
/// most 32,767 characters.
/// </summary>
public static class PathBatches
{
    /// <summary>Leaves room for the executable, the options and the quotes around the paths.</summary>
    private const int MaxCharacters = 24_000;

    private const int SeparatorAndQuotes = 3;

    /// <returns>All paths in their order, in batches of at least one.</returns>
    public static IEnumerable<IReadOnlyList<string>> Split(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var batch = new List<string>();
        var characters = 0;
        foreach (var path in paths)
        {
            var length = path.Length + SeparatorAndQuotes;
            if (batch.Count > 0 && characters + length > MaxCharacters)
            {
                yield return batch;
                batch = [];
                characters = 0;
            }

            batch.Add(path);
            characters += length;
        }

        if (batch.Count > 0)
        {
            yield return batch;
        }
    }
}
