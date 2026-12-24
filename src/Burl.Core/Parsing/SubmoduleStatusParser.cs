using System.Text;
using System.Text.RegularExpressions;
using Burl.Core.Submodules;

namespace Burl.Core.Parsing;

/// <summary>
/// Parses <c>git submodule status</c> run at the top of the working tree: per submodule a line of the state character
/// (space, <c>-</c>, <c>+</c> or <c>U</c>), the commit id, a space, the path and, for a checked-out submodule,
/// <c> (&lt;describe&gt;)</c>. git prints the path unquoted; a description is a ref name or an object id, which may contain
/// parentheses but never spaces, so the last <c> (…)</c> is the description.
/// </summary>
public static partial class SubmoduleStatusParser
{
    private const string Commit = "(?<commit>[0-9a-f]{40}|[0-9a-f]{64})";

    /// <exception cref="GitOutputException">A line does not have this shape.</exception>
    public static IReadOnlyList<Submodule> Parse(ReadOnlySpan<byte> output)
    {
        var submodules = new List<Submodule>();
        foreach (var line in Encoding.UTF8.GetString(output).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var match = Line().Match(line);
            if (!match.Success)
            {
                throw new GitOutputException($"git submodule status printed '{line}', which is not '<state><commit> <path> (<description>)'.");
            }

            var state = match.Groups["state"].ValueSpan[0] switch
            {
                '-' => SubmoduleCheckoutState.NotInitialized,
                '+' => SubmoduleCheckoutState.CommitChanged,
                'U' => SubmoduleCheckoutState.Conflict,
                _ => SubmoduleCheckoutState.UpToDate,
            };
            var description = match.Groups["description"];
            submodules.Add(new Submodule(
                match.Groups["path"].Value,
                match.Groups["commit"].Value,
                state,
                description.Success ? description.Value : null));
        }

        return submodules;
    }

    [GeneratedRegex(@"^(?:(?<state>[\-U])" + Commit + @" (?<path>.+)|(?<state>[ +])" + Commit + @" (?<path>.+?)(?: \((?<description>[^ ]+)\))?)$", RegexOptions.CultureInvariant)]
    private static partial Regex Line();
}
