using System.Buffers;
using System.Text.RegularExpressions;
using Burl.Core.Parsing;
using Burl.Core.Trust;

namespace Burl.Core.GitSettings;

/// <summary>
/// Leaves out what can be a password or a token. A setting of another program can have one under any name, so this knows the usual
/// names, prefixes and places, and hides too much rather than too little.
/// </summary>
internal static partial class SettingsSecrets
{
    private const string Hidden = "••••••••";

    private const string More = "…";

    /// <summary>Nothing that git needs is longer, and what is longer is not looked through.</summary>
    private const int MaxLength = 4096;

    /// <summary>What a program is not called: it is the code of a shell.</summary>
    private static readonly SearchValues<char> Code = SearchValues.Create("=()@;|&<>`$");

    /// <param name="entry">The setting; one without a value means yes.</param>
    /// <param name="isCommand">The value is the command line of a program.</param>
    /// <returns><see langword="null"/> when nothing of the value is shown.</returns>
    public static string? ValueOf(ConfigEntry entry, bool isCommand)
    {
        if (entry.Value is not { Length: > 0 } value)
        {
            return entry.Value ?? "true";
        }

        if (value.Length > MaxLength || SecretName().IsMatch(ConfigKey.Split(entry.Key).Variable) || SecretText().IsMatch(value))
        {
            return null;
        }

        return WithoutLogins(isCommand ? ProgramOf(value) : value);
    }

    /// <summary>The key, which can have a URL in its middle.</summary>
    public static string KeyOf(string key) =>
        ConfigKey.Split(key) is not (var section, { } subsection, var variable) ? key
        : subsection.Length > MaxLength ? $"{section}.{Hidden}.{variable}"
        : $"{section}.{WithoutLogins(subsection)}.{variable}";

    /// <summary>The text without user names and passwords in front of the name of a server.</summary>
    private static string WithoutLogins(string text) =>
        Login().Replace(UrlLogin().Replace(text, match => match.Groups["scheme"].Value + WithoutLogin(match.Groups["rest"].Value, match.Groups["scheme"].Value)), Hidden + "@");

    /// <param name="rest">What a URL has behind its scheme, up to the last @.</param>
    /// <param name="scheme">The scheme.</param>
    private static string WithoutLogin(string rest, string scheme)
    {
        // A password can have an @ or a slash in it that belongs into another form.
        if (rest.Contains(':', StringComparison.Ordinal))
        {
            return Hidden + "@";
        }

        var server = rest.Split('/')[0];
        return server.LastIndexOf('@') is var end and >= 0 && !scheme.Contains("ssh", StringComparison.OrdinalIgnoreCase) ? Hidden + rest[end..] : rest;
    }

    /// <summary>A command as a whole when it has nothing but words that everybody uses, and otherwise only its program.</summary>
    private static string ProgramOf(string command)
    {
        var match = Program().Match(command);
        var program = match.Groups["program"].Value;
        if (!match.Success || program.AsSpan().ContainsAny(Code))
        {
            return match.Groups["start"].Value + More;
        }

        return match.Groups["rest"].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).All(word => UsualWord().IsMatch(word))
            ? command
            : $"{match.Groups["start"].Value}{program} {More}";
    }

    /// <summary>git writes the names in small letters.</summary>
    [GeneratedRegex("extraheader|password|passwd|passphrase|token|secret|credentials|(api|access|private)-?key|smtpserveroption|(pass|pwd|pw|pat)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SecretName();

    /// <summary>A login in a header or a command, or a token with the prefix of a known service.</summary>
    [GeneratedRegex(@"authorization:|\b(bearer|basic)\s|(password|passwd|passphrase|token|secret|api[-_]?key)\s*[=:]|\b(gh[opusr]_|github_pat_|glpat-|xox[abeoprs]-|AKIA|sk-)[A-Za-z0-9]", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SecretText();

    [GeneratedRegex(@"(?<scheme>[a-z][a-z0-9+.-]{1,30}://)(?<rest>[^\s""']*@)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex UrlLogin();

    /// <summary><c>user:password@</c> without a scheme, as for a proxy. A drive of Windows is no user.</summary>
    [GeneratedRegex(@"(?<![^\s""'=])(?![A-Za-z]:[\\/])[^\s""'=@:/]*:(?!//)(?:(?!://)[^\s""'])*@", RegexOptions.CultureInvariant)]
    private static partial Regex Login();

    [GeneratedRegex(@"^\s*(?<start>!|ext::)?\s*(?<program>""[^""]*""|'[^']*'|[^\s""']+)(?<rest>\s.*)?$", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Program();

    /// <summary>An option without a value, a place holder, or a command of the programs that nearly everybody has.</summary>
    [GeneratedRegex(@"^(--([a-z][a-z-]*)?|%[A-Za-z]|""?\$(LOCAL|REMOTE|BASE|MERGED)""?|auth|clean|filter-process|git-credential|smudge)$", RegexOptions.CultureInvariant)]
    private static partial Regex UsualWord();
}
