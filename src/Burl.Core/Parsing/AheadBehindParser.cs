using System.Globalization;
using System.Text;

namespace Burl.Core.Parsing;

/// <summary>Parses the ahead/behind counts git prints for <c>%(ahead-behind:…)</c> and <c>rev-list --left-right --count</c>.</summary>
public static class AheadBehindParser
{
    /// <summary>
    /// <c>for-each-ref --format=%(refname)%00%(ahead-behind:&lt;base&gt;)</c>: one line per ref with its name and the
    /// counts separated by a space.
    /// </summary>
    /// <exception cref="GitOutputException">A line is not a ref name and two counts.</exception>
    public static IReadOnlyDictionary<string, (int Ahead, int Behind)> ParseRefs(ReadOnlySpan<byte> output)
    {
        var counts = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        foreach (var line in Encoding.UTF8.GetString(output).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.Split('\0');
            if (fields.Length != 2)
            {
                throw new GitOutputException($"git for-each-ref printed a line with {fields.Length} fields instead of 2.");
            }

            counts[fields[0]] = ParseCounts(fields[1], ' ');
        }

        return counts;
    }

    /// <summary><c>rev-list --left-right --count &lt;branch&gt;...&lt;upstream&gt;</c>: the two counts separated by a tab.</summary>
    /// <exception cref="GitOutputException">The output is not two counts.</exception>
    public static (int Ahead, int Behind) ParseRevList(ReadOnlySpan<byte> output) =>
        ParseCounts(Encoding.UTF8.GetString(output).TrimEnd('\n'), '\t');

    private static (int Ahead, int Behind) ParseCounts(string text, char separator)
    {
        var parts = text.Split(separator);
        if (parts.Length != 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ahead)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var behind))
        {
            throw new GitOutputException($"git printed '{text}' instead of two commit counts.");
        }

        return (ahead, behind);
    }
}
