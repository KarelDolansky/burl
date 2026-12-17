namespace Burl.Host.Editor;

/// <summary>
/// A command line split into an executable and arguments, never run through a shell. Words are separated by
/// whitespace; single or double quotes group a word and are removed. Backslashes are literal, so Windows paths need
/// no escaping. Placeholders are <c>{file}</c> and <c>{line}</c>; a terminal command has a <c>{command}</c> word.
/// </summary>
public sealed record CommandTemplate(string Executable, IReadOnlyList<string> Arguments)
{
    public const string File = "{file}";
    public const string Line = "{line}";
    public const string Command = "{command}";

    public bool HasLine => Arguments.Any(argument => argument.Contains(Line, StringComparison.Ordinal));

    /// <exception cref="FormatException">The text is empty or has an unterminated quote.</exception>
    public static CommandTemplate Parse(string text)
    {
        var words = Split(text);
        if (words.Count == 0)
        {
            throw new FormatException("The command is empty.");
        }

        return new CommandTemplate(words[0], [.. words.Skip(1)]);
    }

    /// <summary>The arguments with <c>{file}</c> and <c>{line}</c> replaced.</summary>
    public IReadOnlyList<string> ExpandArguments(string file, int line) =>
        [.. Arguments.Select(argument => argument
            .Replace(File, file, StringComparison.Ordinal)
            .Replace(Line, line.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal))];

    /// <summary>The arguments of a terminal command with the <c>{command}</c> word replaced by a whole command line.</summary>
    public IReadOnlyList<string> ExpandCommand(string executable, IReadOnlyList<string> arguments) =>
        [.. Arguments.SelectMany(argument => argument == Command ? [executable, .. arguments] : new[] { argument })];

    private static List<string> Split(string text)
    {
        var words = new List<string>();
        var word = new System.Text.StringBuilder();
        var inWord = false;
        char? quote = null;
        foreach (var c in text)
        {
            if (quote is { } open)
            {
                if (c == open)
                {
                    quote = null;
                }
                else
                {
                    word.Append(c);
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
                inWord = true;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (inWord)
                {
                    words.Add(word.ToString());
                    word.Clear();
                    inWord = false;
                }
            }
            else
            {
                word.Append(c);
                inWord = true;
            }
        }

        if (quote is not null)
        {
            throw new FormatException("The command has an unterminated quote.");
        }

        if (inWord)
        {
            words.Add(word.ToString());
        }

        return words;
    }
}
