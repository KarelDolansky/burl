using System.Text.RegularExpressions;

namespace Burl.Core.Remotes;

/// <summary>Tells remote URLs that lead to another machine from everything that runs programs on this one.</summary>
public static partial class RemoteUrl
{
    /// <summary>
    /// Whether git reaches the remote over a network protocol. A local path (also <c>file://</c>) is a repository on
    /// this machine, whose hooks run here on a push, and <c>helper::address</c> or an unknown scheme runs a helper program.
    /// </summary>
    public static bool IsNetwork(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return Scheme().IsMatch(url) || Scp().IsMatch(url);
    }

    /// <summary>
    /// A URL without the password it may contain, and without the user name of HTTP and FTP, which can be a token; other text stays as it is.
    /// </summary>
    public static string WithoutCredentials(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return Password().Replace(UserInfo().Replace(url, "$1"), "$1@");
    }

    [GeneratedRegex("^((?:https?|ftps?)://)[^/]*@", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex UserInfo();

    [GeneratedRegex("^([a-z][a-z0-9+.-]*://[^/:@]*):[^/]*@", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Password();

    [GeneratedRegex("^(https?|ssh|git|git\\+ssh|ssh\\+git|ftps?)://", RegexOptions.CultureInvariant)]
    private static partial Regex Scheme();

    /// <summary>
    /// <c>[user@]host:path</c> by git's rule: a colon before the first slash. One letter before the colon is a Windows
    /// drive, a second colon after it names a helper, and two slashes an unknown scheme.
    /// </summary>
    [GeneratedRegex(@"^[^-/\\:][^/\\:]+:(?!:|//)", RegexOptions.CultureInvariant)]
    private static partial Regex Scp();
}
