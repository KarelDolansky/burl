using System.Globalization;

namespace Burl.Host.Cli;

/// <summary>
/// The value of <c>burl log -L</c> in git's syntax, limited to line numbers: <c>&lt;start&gt;,&lt;end&gt;:&lt;file&gt;</c>,
/// <c>&lt;start&gt;,+&lt;count&gt;:&lt;file&gt;</c> or <c>&lt;end&gt;,-&lt;count&gt;:&lt;file&gt;</c>. As in git, a missing start
/// is line 1, a missing end is the end of the file, and a start after the end is swapped with it.
/// </summary>
/// <param name="StartLine">First line, from 1.</param>
/// <param name="EndLine">Last line; <see cref="int.MaxValue"/> for the end of the file.</param>
/// <param name="File">The file, relative to the current directory, as typed.</param>
public sealed record LineRangeArgument(int StartLine, int EndLine, string File)
{
    /// <summary>The help name of the value.</summary>
    public const string Syntax = "start,end:file";

    /// <summary>The range typed as <paramref name="text"/>, or <see langword="null"/> with the reason in <paramref name="error"/>.</summary>
    public static LineRangeArgument? Parse(string text, out string? error)
    {
        ArgumentNullException.ThrowIfNull(text);
        error = null;
        if (text.StartsWith(':') || text.StartsWith('/'))
        {
            error = $"-L '{text}': only line numbers are supported ({Syntax} or start,+count:file), not /regex/ or :funcname:.";
            return null;
        }

        var colon = text.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0 || colon == text.Length - 1)
        {
            error = $"-L '{text}' is not '{Syntax}'.";
            return null;
        }

        var range = text[..colon];
        var file = text[(colon + 1)..];
        var comma = range.IndexOf(',', StringComparison.Ordinal);
        var startText = comma < 0 ? range : range[..comma];
        var endText = comma < 0 ? string.Empty : range[(comma + 1)..];
        if (!TryLine(startText, 1, out var start) || start < 1)
        {
            error = $"-L '{text}': invalid line number '{startText}'.";
            return null;
        }

        int end;
        if (endText.Length > 0 && endText[0] is '+' or '-')
        {
            if (!TryLine(endText[1..], 0, out var count) || count < 1 || endText.Length == 1)
            {
                error = $"-L '{text}': invalid empty range '{endText}'.";
                return null;
            }

            (start, end) = endText[0] == '+'
                ? (start, (int)Math.Min((long)start + count - 1, int.MaxValue))
                : (Math.Max(1, start - count + 1), start);
        }
        else if (!TryLine(endText, int.MaxValue, out end) || end < 1)
        {
            error = $"-L '{text}': invalid line number '{endText}'.";
            return null;
        }

        return end < start ? new LineRangeArgument(end, start, file) : new LineRangeArgument(start, end, file);
    }

    private static bool TryLine(string text, int empty, out int line)
    {
        if (text.Length == 0)
        {
            line = empty;
            return true;
        }

        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out line);
    }
}
