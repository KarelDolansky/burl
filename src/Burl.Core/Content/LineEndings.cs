using System.Text;

namespace Burl.Core.Content;

public enum LineEnding
{
    Lf,
    CrLf,
    Cr,
}

/// <summary>Line-ending styles of text: which one dominates, and rewriting every line break to one style.</summary>
public static class LineEndings
{
    /// <summary>The most frequent line break; <see cref="LineEnding.Lf"/> for text without line breaks and for ties with LF.</summary>
    public static LineEnding Dominant(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        int lf = 0, crlf = 0, cr = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                lf++;
            }
            else if (text[i] == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    crlf++;
                    i++;
                }
                else
                {
                    cr++;
                }
            }
        }

        return crlf > lf && crlf >= cr ? LineEnding.CrLf : cr > lf && cr > crlf ? LineEnding.Cr : LineEnding.Lf;
    }

    /// <summary>
    /// The text with every line break (LF, CRLF or a lone CR) written as <paramref name="ending"/>. Other Unicode
    /// separators (NEL, LS, PS, form feed) are content to git and stay.
    /// </summary>
    public static string Normalize(string text, LineEnding ending)
    {
        ArgumentNullException.ThrowIfNull(text);
        var separator = ending switch
        {
            LineEnding.Lf => "\n",
            LineEnding.CrLf => "\r\n",
            LineEnding.Cr => "\r",
            _ => throw new ArgumentOutOfRangeException(nameof(ending), ending, null),
        };
        var result = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '\r' when i + 1 < text.Length && text[i + 1] == '\n':
                    result.Append(separator);
                    i++;
                    break;
                case '\r' or '\n':
                    result.Append(separator);
                    break;
                default:
                    result.Append(text[i]);
                    break;
            }
        }

        return result.ToString();
    }
}
