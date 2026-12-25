namespace Burl.Core.Parsing;

/// <summary>
/// Reads the names and e-mails of commits that <c>.mailmap</c> maps. git prints their placeholders as they are for a
/// commit whose author or committer line it cannot read; such a commit has no name and no e-mail.
/// </summary>
internal static class IdentityText
{
    public static string Parse(string printed) => printed is "%aN" or "%aE" or "%cN" or "%cE" ? string.Empty : printed;
}
