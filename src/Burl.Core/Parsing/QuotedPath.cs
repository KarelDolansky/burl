using System.Text;

namespace Burl.Core.Parsing;

/// <summary>
/// Paths as git prints them without <c>-z</c>: a path with a double quote, a backslash or a control character is
/// written in double quotes with C escapes (<c>\t</c>, <c>\"</c>, <c>\\</c>, octal bytes). Burl runs git with
/// <c>core.quotePath=false</c>, so other non-ASCII characters stay as they are.
/// </summary>
public static class QuotedPath
{
    /// <exception cref="GitOutputException">The quoted form is malformed.</exception>
    public static string Unquote(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length < 2 || text[0] != '"' || text[^1] != '"')
        {
            return text;
        }

        var bytes = new List<byte>(text.Length);
        var inner = text[1..^1];
        for (var i = 0; i < inner.Length; i++)
        {
            if (inner[i] != '\\')
            {
                var end = inner.IndexOf('\\', i);
                var plain = end < 0 ? inner[i..] : inner[i..end];
                bytes.AddRange(Encoding.UTF8.GetBytes(plain));
                i += plain.Length - 1;
                continue;
            }

            if (++i >= inner.Length)
            {
                throw new GitOutputException($"The quoted path {text} ends with a backslash.");
            }

            var escape = inner[i];
            if (escape is >= '0' and <= '3')
            {
                if (i + 2 >= inner.Length || !IsOctal(inner[i + 1]) || !IsOctal(inner[i + 2]))
                {
                    throw new GitOutputException($"The quoted path {text} has an invalid octal escape.");
                }

                bytes.Add((byte)(((escape - '0') << 6) | ((inner[i + 1] - '0') << 3) | (inner[i + 2] - '0')));
                i += 2;
                continue;
            }

            bytes.Add(escape switch
            {
                'a' => 0x07,
                'b' => 0x08,
                't' => 0x09,
                'n' => 0x0A,
                'v' => 0x0B,
                'f' => 0x0C,
                'r' => 0x0D,
                '"' => (byte)'"',
                '\\' => (byte)'\\',
                _ => throw new GitOutputException($"The quoted path {text} has the unknown escape \\{escape}."),
            });
        }

        return Encoding.UTF8.GetString([.. bytes]);
    }

    private static bool IsOctal(char c) => c is >= '0' and <= '7';
}
