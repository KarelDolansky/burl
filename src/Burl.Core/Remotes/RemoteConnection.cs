using System.Text.RegularExpressions;

namespace Burl.Core.Remotes;

/// <summary>Recognises output of git that says the remote could not be reached at all.</summary>
public static partial class RemoteConnection
{
    /// <summary>What the user can do about it.</summary>
    public const string Advice = "There is no connection to the remote. Check the network, a VPN or proxy, and the address of the remote.";

    /// <param name="output">The standard error of git in the C locale, which may contain the output of hooks too.</param>
    public static bool HasFailed(string output) => Failure().IsMatch(output);

    /// <summary>The whole beginnings of the lines ssh, git and curl write: a hook may report a refused connection of its own.</summary>
    [GeneratedRegex(
        @"^(ssh: (connect to host|Could not resolve hostname) |fatal: unable to (connect to|look up) |fatal: unable to access '[^']*': (Could not resolve|Couldn't connect|Failed to connect|Connection timed out))",
        RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Failure();
}
