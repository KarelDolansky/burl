using System.Globalization;

namespace Burl.Core.Parsing;

/// <summary>Added and deleted lines of one file; both <see langword="null"/> for a binary file.</summary>
/// <param name="Path">Repository-relative path on the new side.</param>
/// <param name="Additions">Added lines.</param>
/// <param name="Deletions">Deleted lines.</param>
public sealed record LineCounts(string Path, int? Additions, int? Deletions);

/// <summary>
/// Parses the entries of <c>git diff --numstat -z</c>: <c>added\tdeleted\tpath</c> NUL-terminated, or for a rename or
/// copy <c>added\tdeleted\t</c> NUL, old path NUL, new path NUL. A binary file has <c>-</c> for both counts.
/// </summary>
internal static class NumstatParser
{
    /// <summary>Reads the entry that starts at <paramref name="index"/> and moves past it.</summary>
    /// <exception cref="GitOutputException">The entry is malformed or has no path.</exception>
    public static LineCounts ReadEntry(string[] fields, ref int index)
    {
        var parts = fields[index++].Split('\t', 3);
        if (parts.Length != 3)
        {
            throw new GitOutputException("git --numstat printed a line without two counts and a path.");
        }

        var path = parts[2];
        if (path.Length == 0)
        {
            if (index + 1 >= fields.Length)
            {
                throw new GitOutputException("git --numstat printed a rename without both paths.");
            }

            path = fields[index + 1];
            index += 2;
        }

        return new LineCounts(path, Count(parts[0]), Count(parts[1]));
    }

    private static int? Count(string value) =>
        value == "-" ? null
        : int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var count) ? count
        : throw new GitOutputException($"git --numstat printed the count '{value}'.");
}
