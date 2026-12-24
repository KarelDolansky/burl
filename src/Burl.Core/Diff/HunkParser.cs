using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Burl.Core.Content;
using Burl.Core.Parsing;

namespace Burl.Core.Diff;

/// <summary>
/// Reads the <c>@@ -a,b +c,d @@</c> headers of <c>git diff -U0</c> output for one file, its mode change, the line
/// endings of the changed lines and whether they are those of a Git LFS pointer. Content lines start with <c>+</c>, <c>-</c>, a space or <c>\</c>, so no header can be
/// content; the content itself (any encoding) is never decoded.
/// </summary>
public static partial class HunkParser
{
    /// <exception cref="GitOutputException">A header line does not have the expected shape.</exception>
    public static FileHunks Parse(ReadOnlySpan<byte> output)
    {
        var whole = output;
        var hunks = new List<Hunk>();
        var binary = false;
        string? oldMode = null;
        string? newMode = null;
        var endings = output.Contains((byte)'\r') ? new ChangedLineEndings() : null;
        while (!output.IsEmpty)
        {
            var line = ReadLine(ref output);
            if (line.StartsWith("@@ "u8))
            {
                var hunk = ParseHeader(Encoding.ASCII.GetString(line.Length > 200 ? line[..200] : line));
                hunks.Add(hunk);
                endings?.Add(hunk, output);
            }
            else if (line.StartsWith("Binary files "u8) && line.EndsWith(" differ"u8))
            {
                binary = true;
            }
            else
            {
                oldMode ??= After(line, "old mode "u8) ?? After(line, "deleted file mode "u8);
                newMode ??= After(line, "new mode "u8) ?? After(line, "new file mode "u8);
            }
        }

        return new FileHunks(
            hunks,
            binary,
            oldMode is null || newMode is null || oldMode == newMode ? null : new ModeChange(oldMode, newMode),
            endings?.Result,
            LfsPointerParser.IsInDiff(whole));
    }

    /// <summary>The next line without its LF; <paramref name="output"/> moves behind it.</summary>
    internal static ReadOnlySpan<byte> ReadLine(ref ReadOnlySpan<byte> output)
    {
        var end = output.IndexOf((byte)'\n');
        var line = end < 0 ? output : output[..end];
        output = end < 0 ? [] : output[(end + 1)..];
        return line;
    }

    private static string? After(ReadOnlySpan<byte> line, ReadOnlySpan<byte> prefix) =>
        line.StartsWith(prefix) ? Encoding.ASCII.GetString(line[prefix.Length..]) : null;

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
