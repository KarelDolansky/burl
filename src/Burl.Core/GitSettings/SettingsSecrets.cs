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

    /// <summary>The same for one in quotes: a folder of Windows has parentheses.</summary>
    private static readonly SearchValues<char> QuotedCode = SearchValues.Create("=@;|&<>`$");

    /// <param name="entry">The setting; one without a value means yes.</param>
    /// <param name="isCommand">The value is the command line of a program.</param>
    /// <returns><see langword="null"/> when nothing of the value is shown.</returns>
    public static string? ValueOf(ConfigEntry entry, bool isCommand)
    {
        if (entry.Value is not { Length: > 0 } value)
        {
            return entry.Value ?? "true";
        }

        var (section, _, variable) = ConfigKey.Split(entry.Key);
        if (value.Length > MaxLength || (SecretName().IsMatch(variable) && !IsWordOfATrailer(section, variable)) || (!IsNameOfAPerson(section, variable) && SecretText().IsMatch(value)))
        {
            return null;
        }

        if (isCommand)
        {
            return WithoutLogins(ProgramOf(value));
        }

        return Address().Match(value) is { Success: true } address && (variable == "proxy" || address.Groups["scheme"].Success)
            ? WithoutLogin(address) + address.Groups["server"].Value
            : WithoutLogins(value);
    }

    /// <summary>The key, which can have a URL in its middle.</summary>
    public static string KeyOf(string key) =>
        ConfigKey.Split(key) is not (var section, { } subsection, var variable) ? key
        : subsection.Length > MaxLength ? $"{section}.{Hidden}.{variable}"
        : $"{section}.{WithoutLogins(subsection)}.{variable}";

    private static bool IsNameOfAPerson(string section, string variable) => variable == "name" && section is "user" or "author" or "committer";

    /// <summary><c>trailer.sign.key</c> is what stands in the message, such as <c>Signed-off-by</c>.</summary>
    private static bool IsWordOfATrailer(string section, string variable) => section == "trailer" && variable == "key";

    /// <summary>The text without user names and passwords in front of the name of a server.</summary>
    private static string WithoutLogins(string text) =>
        Login().Replace(UrlLogin().Replace(text, WithoutLogin), Hidden + "@");

    /// <param name="address">The scheme, and what follows it up to the last @.</param>
    private static string WithoutLogin(Match address)
    {
        var (scheme, rest) = (address.Groups["scheme"].Value, address.Groups["rest"].Value);

        // A password can have an @ or a slash in it that belongs into another form.
        if (rest.Contains(':', StringComparison.Ordinal))
        {
            return $"{scheme}{Hidden}@";
        }

        var server = rest.Split('/')[0];
        return server.LastIndexOf('@') is var end and >= 0 && !scheme.Contains("ssh", StringComparison.OrdinalIgnoreCase) ? scheme + Hidden + rest[end..] : scheme + rest;
    }

    /// <summary>A command as a whole when it has nothing but words that everybody uses, and otherwise only its program.</summary>
    private static string ProgramOf(string command)
    {
        var match = Program().Match(command);
        var program = match.Groups["program"].Value;
        if (!match.Success || program.AsSpan().ContainsAny(program[0] is '"' or '\'' ? QuotedCode : Code))
        {
            return match.Groups["start"].Value + More;
        }

        return match.Groups["rest"].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).All(word => UsualWord().IsMatch(word))
            ? command
            : $"{match.Groups["start"].Value}{program} {More}";
    }

    /// <summary>git writes the names in small letters. <c>core.askPass</c> is a program, and <c>http.sslCertPasswordProtected</c> yes or no.</summary>
    [GeneratedRegex("extraheader|oauth|passcode|password(?!protected$)|passwd|passphrase|token|secret|credentials?$|(api|access|auth|encryption|license|master|private|session)-?key|session(-?id)?$|smtpserveroption|seed$|(?<!ask)pass[0-9]?$|(pwd|pw|pat)[0-9]?$|(?<!save)cookies?$|creds?$|^(auth|bearer|jwt|key|pin)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SecretName();

    /// <summary>
    /// A login in a header, a command or the parameters of a URL, a private key, or a token with the prefix of a known service. <c>sk-ssh-</c> is a public key.
    /// </summary>
    [GeneratedRegex(@"authorization:|\bcookie:\s*[^\s=]+=|\bx-(auth|key)[a-z-]*:|\b(bearer|basic)\s|(password|passwd|passphrase|passcode|\bpwd|\bpin|\bpin-value|token|secret|(api|access|account|private|secret)[-_]?key)\s*[=:]|(?<!\S)[""']?--?([a-z]+[-_])*(password|passwd|passphrase|passcode|pass|pwd|pat|token|secret|(api|access|private|secret)[-_]?key)[""']?\s+\S|(?<!\S)(-u|--user)[\s=]\s*(?!git@|HEAD:|[a-z]:[\\/]|\d+:\d+(\s|$)|\$\w+:\$)[^\s:]+:(?!//)\S|[?&]([a-z]+-)*(auth|code|key|sig|signature)=|-----BEGIN [A-Z ]*PRIVATE KEY|\b(gh[opusr]_|github_pat_|gl(pat|rt|dt|cbt|ptt|ft|soat|agent|imt)-|xox[abeoprs]-|xapp-(?=[0-9])|AKIA|dckr_pat_|shpat_|dop_v1_|whsec_|tskey-|age-secret-key-|ATATT|ATBB|ATCTT|AIza|npm_|pypi-(?=[a-z0-9_-]{16})|hf_|ya29\.|[rs]k_live_|sk-(?!ssh-|ecdsa-))[A-Za-z0-9]|\b(?-i:ASIA[A-Z0-9]{12}|SG\.[A-Za-z0-9_-]{12}|hvs\.[A-Za-z0-9_-]{12}|eyJ[A-Za-z0-9_-]{12})", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SecretText();

    /// <summary>A value that is an address as a whole. A password in it can have spaces and quotes.</summary>
    [GeneratedRegex(@"^(?<scheme>[a-z][a-z0-9+.-]{1,30}://)?(?<rest>.*@)(?<server>[^@]*)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Address();

    [GeneratedRegex(@"(?<scheme>[a-z][a-z0-9+.-]{1,30}://)(?<rest>\S*@)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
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
