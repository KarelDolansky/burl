using System.Text;

namespace Burl.Core.Parsing;

/// <summary>One move of HEAD from its reflog.</summary>
/// <param name="Commit">Full id of the commit HEAD moved to.</param>
/// <param name="At">When it moved.</param>
/// <param name="Message">What moved it (<c>commit: …</c>, <c>reset: moving to …</c>).</param>
public sealed record HeadMove(string Commit, DateTimeOffset At, string Message);

/// <summary>Parses <c>git log --walk-reflogs -z --date=raw --format=<see cref="Format"/></c>, and the file of a reflog.</summary>
public static class ReflogParser
{
    /// <summary>Commit id, selector (with <c>--date=raw</c> the time: <c>HEAD@{1700000000 +0100}</c>) and message.</summary>
    public const string Format = "tformat:%H%x00%gd%x00%gs";

    private const int FieldCount = 3;

    /// <exception cref="GitOutputException">The output is not NUL-terminated or has a partial entry.</exception>
    public static IReadOnlyList<HeadMove> Parse(ReadOnlySpan<byte> output)
    {
        if (output.IsEmpty)
        {
            return [];
        }

        if (output[^1] != 0)
        {
            throw new GitOutputException("git reflog output is not NUL-terminated.");
        }

        var fields = Encoding.UTF8.GetString(output[..^1]).Split('\0');
        if (fields.Length % FieldCount != 0)
        {
            throw new GitOutputException($"git log --walk-reflogs printed {fields.Length} fields, which is not a whole number of entries.");
        }

        var moves = new List<HeadMove>(fields.Length / FieldCount);
        for (var i = 0; i < fields.Length; i += FieldCount)
        {
            var selector = fields[i + 1];
            var start = selector.IndexOf("@{", StringComparison.Ordinal);
            if (start < 0 || !selector.EndsWith('}'))
            {
                throw new GitOutputException($"'{selector}' is not a reflog selector with a time.");
            }

            moves.Add(new HeadMove(fields[i], CommitDate.Parse(selector[(start + 2)..^1]), fields[i + 2]));
        }

        return moves;
    }

    /// <summary>The commits in the file of a reflog, last move first.</summary>
    /// <inheritdoc cref="Entries"/>
    public static IEnumerable<string> ParseFile(ReadOnlySpan<byte> content) => Entries(content).Select(entry => entry.New).Reverse();

    /// <summary>All ids in the file of a reflog, last move first: also those that a move left, whose own entry can be missing.</summary>
    /// <inheritdoc cref="Entries"/>
    public static IEnumerable<string> IdsInFile(ReadOnlySpan<byte> content) =>
        Entries(content).SelectMany(entry => new[] { entry.Old, entry.New }).Reverse().Where(id => id.Any(character => character != '0'));

    /// <remarks>
    /// Each line is <c>&lt;old id&gt; &lt;new id&gt; &lt;who and when&gt; TAB &lt;message&gt;</c>. After a power failure the last
    /// ones can be cut off or full of zeros, and the next one then follows the zeros. Other lines are left out.
    /// </remarks>
    private static List<(string Old, string New)> Entries(ReadOnlySpan<byte> content) =>
    [
        .. Encoding.UTF8.GetString(content)
            .Split('\n')
            .Select(line => line.TrimStart('\0').Split(' ', 3))
            .Where(fields => fields.Length == 3 && fields.Take(2).All(IsObjectId))
            .Select(fields => (fields[0], fields[1])),
    ];

    private static bool IsObjectId(string text) => text.Length is 40 or 64 && text.All(char.IsAsciiHexDigit);
}
