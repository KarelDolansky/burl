using System.Text;

namespace Burl.Core.GitSettings;

/// <summary>Finds the comments that git drops: it writes the whole line of a setting again, and leaves out what stood behind the value.</summary>
internal static class ConfigComments
{
    /// <param name="before">The config file before a change.</param>
    /// <param name="after">The file after it.</param>
    public static IReadOnlyList<string> LostBetween(ReadOnlySpan<byte> before, ReadOnlySpan<byte> after)
    {
        var left = In(Encoding.UTF8.GetString(after));
        var lost = new List<string>();
        foreach (var comment in In(Encoding.UTF8.GetString(before)))
        {
            if (!left.Remove(comment))
            {
                lost.Add(comment);
            }
        }

        return lost;
    }

    /// <summary>The comments of a config file: from a <c>#</c> or <c>;</c> outside of quotes to the end of the line.</summary>
    private static List<string> In(string text)
    {
        var comments = new List<string>();
        var isQuoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '\\':
                    // Takes the next character as it is, also the end of the line.
                    i += text.AsSpan(i + 1).StartsWith("\r\n") ? 2 : 1;
                    break;
                case '"':
                    isQuoted = !isQuoted;
                    break;
                case '\n':
                    isQuoted = false;
                    break;
                case '#' or ';' when !isQuoted:
                    var end = text.IndexOf('\n', i);
                    comments.Add(text[i..(end < 0 ? text.Length : end)].TrimEnd());
                    i = end < 0 ? text.Length : end;
                    break;
            }
        }

        return comments;
    }
}
