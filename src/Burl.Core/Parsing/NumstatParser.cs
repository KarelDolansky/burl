using System.Globalization;
using System.Text;

namespace Burl.Core.Parsing;

/// <summary>Added and deleted lines of one file; both <see langword="null"/> for a binary file.</summary>
/// <param name="Path">Repository-relative path on the new side.</param>
/// <param name="Additions">Added lines.</param>
/// <param name="Deletions">Deleted lines.</param>
public sealed record LineCounts(string Path, int? Additions, int? Deletions);

/// <summary>
/// Parses <c>git diff --numstat -z</c>: <c>added\tdeleted\tpath</c> NUL-terminated, or for a rename or copy
/// <c>added\tdeleted\t</c> NUL, old path NUL, new path NUL. A binary file has <c>-</c> for both counts.
/// </summary>
public static class NumstatParser
{
    /// <exception cref="GitOutputException">The output has a malformed line or a missing path.</exception>
    public static IReadOnlyList<LineCounts> Parse(ReadOnlySpan<byte> output)
    {
        if (output.IsEmpty)
        {
            return [];
        }

        if (output[^1] != 0)
        {
            throw new GitOutputException("git --numstat output is not NUL-terminated.");
        }

        var fields = Encoding.UTF8.GetString(output[..^1]).Split('\0');
        var counts = new List<LineCounts>();
        var i = 0;
        while (i < fields.Length)
        {
            var parts = fields[i++].Split('\t', 3);
            if (parts.Length != 3)
            {
                throw new GitOutputException("git --numstat printed a line without two counts and a path.");
            }

            var path = parts[2];
            if (path.Length == 0)
            {
                if (i + 1 >= fields.Length)
                {
                    throw new GitOutputException("git --numstat printed a rename without both paths.");
                }

                path = fields[i + 1];
                i += 2;
            }

            counts.Add(new LineCounts(path, Count(parts[0]), Count(parts[1])));
        }

        return counts;
    }

    private static int? Count(string value) =>
        value == "-" ? null
        : int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var count) ? count
        : throw new GitOutputException($"git --numstat printed the count '{value}'.");
}
