using System.Text;
using Burl.Core.Diff;

namespace Burl.Core.Content;

public enum LineEnding
{
    Lf,
    CrLf,
    Cr,
}

/// <summary>The line endings of a whole text.</summary>
public enum LineEndingStyle
{
    Lf,
    CrLf,
    Cr,
    Mixed,
}

/// <summary>
/// Line-ending styles of text: which one dominates, and rewriting line breaks (LF, CRLF or a lone CR) to one style or to
/// those of another text. Other Unicode separators (NEL, LS, PS, form feed) are content to git and stay.
/// </summary>
public static class LineEndings
{
    /// <summary>The most frequent line break; <see cref="LineEnding.Lf"/> for text without line breaks and for ties with LF.</summary>
    public static LineEnding Dominant(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        int lf = 0, crlf = 0, cr = 0;
        foreach (var (_, ending) in Breaks(text))
        {
            switch (ending)
            {
                case LineEnding.Lf:
                    lf++;
                    break;
                case LineEnding.CrLf:
                    crlf++;
                    break;
                case LineEnding.Cr:
                    cr++;
                    break;
            }
        }

        return crlf > lf && crlf >= cr ? LineEnding.CrLf : cr > lf && cr > crlf ? LineEnding.Cr : LineEnding.Lf;
    }

    /// <summary>The style of all line breaks; <see langword="null"/> for text without line breaks.</summary>
    public static LineEndingStyle? Style(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        LineEnding? style = null;
        foreach (var (_, ending) in Breaks(text))
        {
            if (style is not null && style != ending)
            {
                return LineEndingStyle.Mixed;
            }

            style = ending;
        }

        return style switch
        {
            null => null,
            LineEnding.Lf => LineEndingStyle.Lf,
            LineEnding.CrLf => LineEndingStyle.CrLf,
            LineEnding.Cr => LineEndingStyle.Cr,
            _ => throw new ArgumentOutOfRangeException(nameof(text), style, null),
        };
    }

    /// <summary>How the line endings of two texts differ; <see langword="null"/> when they do not or a text has none.</summary>
    public static LineEndingChange? Compare(string oldText, string newText)
    {
        ArgumentNullException.ThrowIfNull(oldText);
        ArgumentNullException.ThrowIfNull(newText);
        if (Style(oldText) is not { } old || Style(newText) is not { } current || old == current)
        {
            return null;
        }

        return new LineEndingChange(old, current, Normalize(oldText, LineEnding.Lf) == Normalize(newText, LineEnding.Lf));
    }

    /// <summary>Whether the text has line breaks of more than one style.</summary>
    public static bool IsMixed(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Breaks(text).DistinctBy(lineBreak => lineBreak.Ending).Skip(1).Any();
    }

    /// <summary>The text with every line break written as <paramref name="ending"/>.</summary>
    public static string Normalize(string text, LineEnding ending)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Rewrite(text, _ => ending);
    }

    /// <summary>
    /// The edited text with the line breaks of the original: an unchanged line keeps its own, a changed one that of the
    /// line it replaces, and an added one gets the dominant style.
    /// </summary>
    /// <param name="edited">The edited text, with line breaks of any style.</param>
    /// <param name="original">The text before the edit.</param>
    /// <param name="hunks">The changes from <paramref name="original"/> to <paramref name="edited"/>, compared without regard to their styles.</param>
    public static string Restore(string edited, string original, IReadOnlyList<Hunk> hunks)
    {
        ArgumentNullException.ThrowIfNull(edited);
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(hunks);
        var originals = Breaks(original).Select(lineBreak => lineBreak.Ending).ToList();
        var dominant = Dominant(original);
        var endings = new List<LineEnding>();
        var next = 0;
        foreach (var hunk in hunks)
        {
            var unchanged = hunk.NewCount == 0 ? hunk.NewStart : hunk.NewStart - 1;
            while (endings.Count < unchanged)
            {
                endings.Add(Original(next++));
            }

            endings.AddRange(Enumerable.Range(0, hunk.NewCount).Select(line => line < hunk.OldCount ? Original(next + line) : dominant));
            next += hunk.OldCount;
        }

        return Rewrite(edited, line => line < endings.Count ? endings[line] : Original(next + line - endings.Count));

        LineEnding Original(int line) => line < originals.Count ? originals[line] : dominant;
    }

    /// <summary>
    /// Replaces the break at the end of every line, counted from 0. An empty line with LF after a line with CR gets CRLF,
    /// because the two characters would be one line break.
    /// </summary>
    private static string Rewrite(string text, Func<int, LineEnding> ending)
    {
        var result = new StringBuilder(text.Length);
        var start = 0;
        var line = 0;
        foreach (var (index, old) in Breaks(text))
        {
            result.Append(text, start, index - start);
            var replacement = ending(line++);
            var joinsPrevious = replacement == LineEnding.Lf && result.Length > 0 && result[^1] == '\r';
            result.Append(Characters(joinsPrevious ? LineEnding.CrLf : replacement));
            start = index + Characters(old).Length;
        }

        return result.Append(text, start, text.Length - start).ToString();
    }

    private static IEnumerable<(int Index, LineEnding Ending)> Breaks(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                yield return (i, LineEnding.Lf);
            }
            else if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                yield return (i++, LineEnding.CrLf);
            }
            else if (text[i] == '\r')
            {
                yield return (i, LineEnding.Cr);
            }
        }
    }

    private static string Characters(LineEnding ending) => ending switch
    {
        LineEnding.Lf => "\n",
        LineEnding.CrLf => "\r\n",
        LineEnding.Cr => "\r",
        _ => throw new ArgumentOutOfRangeException(nameof(ending), ending, null),
    };
}
