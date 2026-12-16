using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Burl.Core.Parsing;

namespace Burl.Core.Diff;

/// <summary>
/// Reads the <c>@@ -a,b +c,d @@</c> headers of <c>git diff -U0</c> output for one file. Content lines start with
/// <c>+</c>, <c>-</c>, a space or <c>\</c>, so only headers start with <c>@@</c>; the content itself (any encoding)
/// is never decoded.
/// </summary>
public static partial class HunkParser
{
    private static readonly byte[] BinaryMarker = Encoding.ASCII.GetBytes("Binary files ");

    /// <exception cref="GitOutputException">A header line does not have the expected shape.</exception>
    public static FileHunks Parse(ReadOnlySpan<byte> output)
    {
        var hunks = new List<Hunk>();
        var binary = false;
        while (!output.IsEmpty)
        {
            var end = output.IndexOf((byte)'\n');
            var line = end < 0 ? output : output[..end];
            output = end < 0 ? [] : output[(end + 1)..];

            if (line.StartsWith("@@ "u8))
            {
                hunks.Add(ParseHeader(Encoding.ASCII.GetString(line.Length > 200 ? line[..200] : line)));
            }
            else if (line.StartsWith(BinaryMarker) && line.EndsWith(" differ"u8))
            {
                binary = true;
            }
        }

        return new FileHunks(hunks, binary);
    }

    private static Hunk ParseHeader(string line)
    {
        var match = Header().Match(line);
        if (!match.Success)
        {
            throw new GitOutputException($"git diff printed an unexpected hunk header '{line}'.");
        }

        return new Hunk(
            Number(match.Groups["oldStart"].Value),
            match.Groups["oldCount"].Success ? Number(match.Groups["oldCount"].Value) : 1,
            Number(match.Groups["newStart"].Value),
            match.Groups["newCount"].Success ? Number(match.Groups["newCount"].Value) : 1);
    }

    private static int Number(string value) => int.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^@@ -(?<oldStart>\d+)(?:,(?<oldCount>\d+))? \+(?<newStart>\d+)(?:,(?<newCount>\d+))? @@", RegexOptions.CultureInvariant)]
    private static partial Regex Header();
}
