using Burl.Core.Content;

namespace Burl.Core.Diff;

/// <summary>
/// Compares the line endings of the removed and the added lines of a zero-context diff. git prints the lines as it
/// compares them, after <c>core.autocrlf</c> and the <c>text</c> attributes, so a line that only looks different on disk
/// is not among them.
/// </summary>
internal sealed class ChangedLineEndings
{
    [Flags]
    private enum Endings
    {
        None = 0,
        Lf = 1,
        CrLf = 2,
    }

    private Endings _old;
    private Endings _new;
    private bool _only = true;

    /// <summary>The change over all added hunks; <see langword="null"/> when no hunk changed line endings.</summary>
    public LineEndingChange? Result =>
        _old == Endings.None ? null : new LineEndingChange(Style(_old), Style(_new), _only);

    /// <param name="hunk">The hunk.</param>
    /// <param name="body">The output behind the header of the hunk.</param>
    public void Add(Hunk hunk, ReadOnlySpan<byte> body)
    {
        var removed = body;
        var old = ReadSide(ref body, hunk.OldCount);
        var added = body;
        var current = ReadSide(ref body, hunk.NewCount);
        if (old != Endings.None && current != Endings.None && old != current)
        {
            _old |= old;
            _new |= current;
        }

        _only = _only && hunk.OldCount == hunk.NewCount && HaveSameText(removed, added, hunk.OldCount);
    }

    private static Endings ReadSide(ref ReadOnlySpan<byte> body, int count)
    {
        var endings = Endings.None;
        for (var line = 0; line < count; line++)
        {
            var ending = HunkParser.ReadLine(ref body).EndsWith("\r"u8) ? Endings.CrLf : Endings.Lf;
            if (body.StartsWith("\\"u8))
            {
                HunkParser.ReadLine(ref body);
            }
            else
            {
                endings |= ending;
            }
        }

        return endings;
    }

    private static bool HaveSameText(ReadOnlySpan<byte> removed, ReadOnlySpan<byte> added, int count)
    {
        for (var line = 0; line < count; line++)
        {
            if (!ReadText(ref removed).SequenceEqual(ReadText(ref added)))
            {
                return false;
            }
        }

        return true;
    }

    private static ReadOnlySpan<byte> ReadText(ref ReadOnlySpan<byte> side)
    {
        var line = HunkParser.ReadLine(ref side)[1..];
        return line.EndsWith("\r"u8) ? line[..^1] : line;
    }

    private static LineEndingStyle Style(Endings endings) => endings switch
    {
        Endings.Lf => LineEndingStyle.Lf,
        Endings.CrLf => LineEndingStyle.CrLf,
        _ => LineEndingStyle.Mixed,
    };
}
