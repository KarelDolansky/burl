namespace Burl.Core.Ssh;

/// <summary>Builds command lines for the remote login shell, which must be POSIX-compatible (sh, dash, bash, zsh, ksh).</summary>
public static class PosixShell
{
    /// <summary>One word in single quotes: nothing in it is expanded.</summary>
    /// <exception cref="ArgumentException">The text contains a NUL character, which no command argument can hold.</exception>
    public static string Quote(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("A shell word cannot contain a NUL character.", nameof(text));
        }

        return "'" + text.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
    }

    /// <summary>A remote path as a word: <c>~</c> and a leading <c>~/</c> become the home directory, the rest is quoted.</summary>
    public static string QuotePath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path == "~")
        {
            return "\"$HOME\"";
        }

        return path.StartsWith("~/", StringComparison.Ordinal) ? "\"$HOME\"/" + Quote(path[2..]) : Quote(path);
    }
}
