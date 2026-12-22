using System.ComponentModel;
using System.Diagnostics;
using Burl.Core.Processes;

namespace Burl.Host.Editor;

/// <summary>
/// Opens a page in the default browser: the shell on Windows, <c>xdg-open</c> on Linux. Only https pages on the hosts
/// Burl links to are opened, so the UI cannot be made to start other programs through a URL.
/// </summary>
public sealed class WebPageOpener(ISystemEnvironment environment, ExecutableLocator locator, IProcessStarter starter)
{
    private static readonly string[] AllowedHosts = [Core.GitHub.GitHubRepository.Host];

    /// <summary>Whether <paramref name="url"/> is a page Burl opens.</summary>
    public static bool IsAllowed(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return url.IsAbsoluteUri
            && url.Scheme == Uri.UriSchemeHttps
            && url.IsDefaultPort
            && string.IsNullOrEmpty(url.UserInfo)
            && AllowedHosts.Contains(url.Host, StringComparer.OrdinalIgnoreCase);
    }

    /// <exception cref="ArgumentException">The page is not one Burl opens.</exception>
    /// <exception cref="EditorLaunchException">No browser can be started.</exception>
    public void Open(Uri url)
    {
        if (!IsAllowed(url))
        {
            throw new ArgumentException($"Burl opens only https pages on {string.Join(", ", AllowedHosts)}.", nameof(url));
        }

        var startInfo = environment.IsWindows
            ? new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true }
            : XdgOpen(url.AbsoluteUri);
        try
        {
            starter.Start(startInfo);
        }
        catch (Win32Exception e)
        {
            throw new EditorLaunchException(EditorFailureKind.Unavailable, $"The page could not be opened: {e.Message}", e);
        }
    }

    private ProcessStartInfo XdgOpen(string url)
    {
        var xdgOpen = locator.FindOnPath("xdg-open")
            ?? throw new EditorLaunchException(EditorFailureKind.Unavailable, "xdg-open is not installed, so web pages cannot be opened.");
        return new ProcessStartInfo(xdgOpen) { UseShellExecute = false, ArgumentList = { url } };
    }
}
