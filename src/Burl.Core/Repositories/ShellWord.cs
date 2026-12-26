using System.Text.RegularExpressions;

namespace Burl.Core.Repositories;

/// <summary>
/// Names for commands that the user is asked to run. The repository may come from somebody else, and its names must not
/// be anything else for a shell.
/// </summary>
internal static partial class ShellWord
{
    /// <summary>Whether every shell takes it for one word without quotes that is no option.</summary>
    public static bool IsPlain(string text) => Plain().IsMatch(text);

    [GeneratedRegex(@"\A[\p{L}\p{Nd}_][\p{L}\p{Nd}_./+=-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex Plain();
}
