using System.Globalization;
using System.Text;
using Burl.Core.Blame;

namespace Burl.Core.Parsing;

/// <summary>
/// Parses <c>git blame --incremental</c> line by line, so chunks can be shown while git still works. Each group is
/// <c>&lt;id&gt; &lt;source line&gt; &lt;result line&gt; &lt;count&gt;</c>, then the commit's headers the first time the commit
/// appears (<c>author</c>, <c>author-mail</c>, <c>author-time</c>, <c>author-tz</c>, the same for the committer,
/// <c>summary</c>, <c>boundary</c>, <c>previous &lt;id&gt; &lt;path&gt;</c>), and always <c>filename &lt;path&gt;</c> last.
/// </summary>
public sealed class BlameParser
{
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _headers = new(StringComparer.Ordinal);
    private Group? _group;
    private bool _boundary;

    /// <summary>Parses a complete output.</summary>
    /// <exception cref="GitOutputException">The output is malformed.</exception>
    public static IReadOnlyList<BlameChunk> Parse(ReadOnlySpan<byte> output)
    {
        var parser = new BlameParser();
        var chunks = new List<BlameChunk>();
        var text = Encoding.UTF8.GetString(output);
        foreach (var line in text.Split('\n'))
        {
            if (parser.Feed(line) is { } chunk)
            {
                chunks.Add(chunk);
            }
        }

        parser.Complete();
        return chunks;
    }

    /// <summary>Takes the next line (without its line break); returns the chunk that line completes.</summary>
    /// <exception cref="GitOutputException">The line does not fit the format.</exception>
    public BlameChunk? Feed(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (_group is null)
        {
            if (line.Length == 0)
            {
                return null;
            }

            _group = ParseGroupHeader(line);
            return null;
        }

        var space = line.IndexOf(' ', StringComparison.Ordinal);
        var key = space < 0 ? line : line[..space];
        var value = space < 0 ? string.Empty : line[(space + 1)..];
        if (key == "boundary")
        {
            _boundary = true;
            return null;
        }

        if (key != "filename")
        {
            _headers[key] = value;
            return null;
        }

        var group = _group;
        _group = null;
        var commit = _seen.Add(group.CommitId) ? CreateCommit(group.CommitId) : null;
        _headers.Clear();
        _boundary = false;
        return new BlameChunk(group.CommitId, group.ResultLine, group.Count, group.SourceLine, QuotedPath.Unquote(value), commit);
    }

    /// <summary>Checks that the output did not stop inside a group.</summary>
    /// <exception cref="GitOutputException">A group has no <c>filename</c> line.</exception>
    public void Complete()
    {
        if (_group is not null)
        {
            throw new GitOutputException($"git blame output ends inside the group of {_group.CommitId}.");
        }
    }

    private static Group ParseGroupHeader(string line)
    {
        var fields = line.Split(' ');
        if (fields.Length != 4
            || fields[0].Length is not (40 or 64)
            || !fields[0].All(char.IsAsciiHexDigitLower)
            || !TryParseNumber(fields[1], out var source)
            || !TryParseNumber(fields[2], out var result)
            || !TryParseNumber(fields[3], out var count))
        {
            throw new GitOutputException($"Unexpected git blame line '{line}'.");
        }

        return new Group(fields[0], source, result, count);
    }

    private BlameCommit CreateCommit(string id)
    {
        string? previousCommit = null;
        string? previousPath = null;
        if (_headers.TryGetValue("previous", out var previous))
        {
            var space = previous.IndexOf(' ', StringComparison.Ordinal);
            if (space < 0)
            {
                throw new GitOutputException($"git blame 'previous {previous}' of {id} has no path.");
            }

            previousCommit = previous[..space];
            previousPath = QuotedPath.Unquote(previous[(space + 1)..]);
        }

        return new BlameCommit(
            id,
            Header(id, "author"),
            Mail(Header(id, "author-mail")),
            Date(id, "author"),
            Header(id, "committer"),
            Mail(Header(id, "committer-mail")),
            Date(id, "committer"),
            Header(id, "summary"),
            _boundary,
            previousCommit,
            previousPath);
    }

    private string Header(string id, string key) =>
        _headers.TryGetValue(key, out var value)
            ? value
            : throw new GitOutputException($"git blame gave no '{key}' for {id}.");

    private DateTimeOffset Date(string id, string role)
    {
        var time = Header(id, role + "-time");
        var zone = Header(id, role + "-tz");
        if (!long.TryParse(time, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var seconds)
            || zone.Length != 5
            || zone[0] is not ('+' or '-')
            || !int.TryParse(zone.AsSpan(1, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var hours)
            || !int.TryParse(zone.AsSpan(3, 2), NumberStyles.None, CultureInfo.InvariantCulture, out var minutes))
        {
            throw new GitOutputException($"git blame gave an invalid {role} date '{time} {zone}' for {id}.");
        }

        var offset = new TimeSpan(hours, minutes, 0);
        return DateTimeOffset.FromUnixTimeSeconds(seconds).ToOffset(zone[0] == '-' ? -offset : offset);
    }

    private static string Mail(string value) =>
        value.Length >= 2 && value[0] == '<' && value[^1] == '>' ? value[1..^1] : value;

    private static bool TryParseNumber(string text, out int value) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value > 0;

    private sealed record Group(string CommitId, int SourceLine, int ResultLine, int Count);
}
