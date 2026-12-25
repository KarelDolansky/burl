using System.Globalization;
using System.Text;

namespace Burl.Core.Parsing;

/// <summary>Parses the annotated tags of <c>git cat-file --batch</c> for the objects they point at.</summary>
public static class TagTargetParser
{
    private const string TargetField = "object ";

    /// <returns>Id of each tag object with the id it points at, which can be another tag.</returns>
    /// <exception cref="GitOutputException">The output has something else than whole tag objects.</exception>
    public static IReadOnlyList<(string Tag, string Target)> Parse(ReadOnlySpan<byte> output)
    {
        var tags = new List<(string, string)>();
        while (!output.IsEmpty)
        {
            var header = TakeLine(ref output);
            if (header.Split(' ') is not [var id, "tag", var size]
                || !int.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out var length)
                || output.Length <= length)
            {
                throw new GitOutputException($"git cat-file printed '{header}' instead of a tag.");
            }

            var content = output[..length];
            var target = TakeLine(ref content);
            if (!target.StartsWith(TargetField, StringComparison.Ordinal))
            {
                throw new GitOutputException($"The tag object {id} does not start with the object it points at.");
            }

            tags.Add((id, target[TargetField.Length..]));
            output = output[(length + 1)..];
        }

        return tags;
    }

    private static string TakeLine(ref ReadOnlySpan<byte> text)
    {
        var end = text.IndexOf((byte)'\n');
        if (end < 0)
        {
            throw new GitOutputException("git cat-file printed a line without an end.");
        }

        var line = Encoding.UTF8.GetString(text[..end]);
        text = text[(end + 1)..];
        return line;
    }
}
