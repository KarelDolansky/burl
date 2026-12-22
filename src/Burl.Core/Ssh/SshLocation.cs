using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Burl.Core.Ssh;

/// <summary>An SSH destination: an optional user, a host name, address or alias from <c>~/.ssh/config</c>, and a port.</summary>
public sealed partial record SshDestination
{
    public SshDestination(string? user, string host, int? port)
    {
        if (user is not null && !NamePattern().IsMatch(user))
        {
            throw new ArgumentException($"'{user}' is not a valid SSH user name.", nameof(user));
        }

        if (!HostPattern().IsMatch(host))
        {
            throw new ArgumentException($"'{host}' is not a valid SSH host.", nameof(host));
        }

        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), port, "A port is between 1 and 65535.");
        }

        User = user;
        Host = host;
        Port = port;
    }

    public string? User { get; }

    public string Host { get; }

    public int? Port { get; }

    /// <summary>The destination argument of <c>ssh</c>: <c>[user@]host</c>.</summary>
    public string Target => User is null ? Host : $"{User}@{Host}";

    public override string ToString() => Port is null ? Target : string.Create(CultureInfo.InvariantCulture, $"{Target}:{Port}");

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9._-]*$")]
    private static partial Regex NamePattern();

    /// <summary>A name or IPv4 address (never starting with <c>-</c>, which ssh would read as an option), or an IPv6 address.</summary>
    [GeneratedRegex(@"^([A-Za-z0-9_][A-Za-z0-9._-]*|[0-9A-Fa-f:]+:[0-9A-Fa-f:.]*)$")]
    private static partial Regex HostPattern();
}

/// <summary>
/// A repository on another machine: <c>ssh://[user@]host[:port]/path</c> or <c>[user@]host:path</c>, as git writes
/// them. A relative path, and <c>/~/path</c> in the URL form, are relative to the remote home directory (<c>~/path</c>).
/// </summary>
public sealed partial record SshLocation(SshDestination Destination, string Path)
{
    private const string Scheme = "ssh://";

    /// <summary>The canonical URL, which identifies the repository in settings and the trust store.</summary>
    public override string ToString()
    {
        var path = Path.StartsWith('/') ? Path : "/" + Path;
        var host = Destination.Host.Contains(':', StringComparison.Ordinal) ? $"[{Destination.Host}]" : Destination.Host;
        var user = Destination.User is null ? string.Empty : Destination.User + "@";
        var port = Destination.Port is null ? string.Empty : string.Create(CultureInfo.InvariantCulture, $":{Destination.Port}");
        return $"{Scheme}{user}{host}{port}{path}";
    }

    /// <summary>Whether <paramref name="text"/> names a remote repository (it may still be invalid).</summary>
    public static bool LooksRemote(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase) || ScpPattern().IsMatch(text);
    }

    /// <summary>Parses a remote location; false for a local path.</summary>
    /// <exception cref="ArgumentException">The text is a remote location with an invalid user, host, port or path.</exception>
    public static bool TryParse(string text, [NotNullWhen(true)] out SshLocation? location)
    {
        ArgumentNullException.ThrowIfNull(text);
        location = null;
        if (text.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
        {
            var match = UrlPattern().Match(text);
            if (!match.Success)
            {
                throw new ArgumentException($"'{text}' is not a valid ssh:// location. Use ssh://[user@]host[:port]/path.", nameof(text));
            }

            var host = match.Groups["ipv6"].Success ? match.Groups["ipv6"].Value : match.Groups["host"].Value;
            int? port = match.Groups["port"].Success ? int.Parse(match.Groups["port"].Value, CultureInfo.InvariantCulture) : null;
            var path = match.Groups["path"].Value;
            path = path == "/~" ? "~" : path.StartsWith("/~/", StringComparison.Ordinal) ? path[1..] : path;
            location = Create(match.Groups["user"].Success ? match.Groups["user"].Value : null, host, port, path, text);
            return true;
        }

        var scp = ScpPattern().Match(text);
        if (!scp.Success)
        {
            return false;
        }

        var scpPath = scp.Groups["path"].Value;
        scpPath = scpPath.Length == 0 ? "~" : scpPath.StartsWith('/') || scpPath == "~" || scpPath.StartsWith("~/", StringComparison.Ordinal) ? scpPath : "~/" + scpPath;
        location = Create(scp.Groups["user"].Success ? scp.Groups["user"].Value : null, scp.Groups["host"].Value, null, scpPath, text);
        return true;
    }

    private static SshLocation Create(string? user, string host, int? port, string path, string text)
    {
        if (path.Contains('\0', StringComparison.Ordinal) || path.Contains('\n', StringComparison.Ordinal))
        {
            throw new ArgumentException($"The path of '{text}' contains a control character.", nameof(text));
        }

        var trimmed = path.Length > 1 ? path.TrimEnd('/') : path;
        return new SshLocation(new SshDestination(user, host, port), trimmed);
    }

    [GeneratedRegex(@"^ssh://(?:(?<user>[^@/]+)@)?(?:\[(?<ipv6>[^\]]+)\]|(?<host>[^:/\[\]]+))(?::(?<port>[0-9]{1,5}))?(?<path>/.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex UrlPattern();

    /// <summary>git's scp-like syntax: a colon before any slash. A single letter before the colon is a Windows drive.</summary>
    [GeneratedRegex(@"^(?:(?<user>[^@/:\\]+)@)?(?<host>[^@/:\\]{2,}):(?<path>[^\\]*)$")]
    private static partial Regex ScpPattern();
}
