using System.ComponentModel;
using System.Diagnostics;
using Burl.Core.Processes;

namespace Burl.Host.Editor;

/// <summary>Opens a directory in the system file manager: Explorer on Windows, <c>xdg-open</c> on Linux.</summary>
public sealed class FolderOpener(ISystemEnvironment environment, ExecutableLocator locator, IProcessStarter starter)
{
    /// <param name="directory">Absolute path of an existing directory.</param>
    /// <exception cref="EditorLaunchException">No file manager can be started.</exception>
    public void Open(string directory)
    {
        var startInfo = environment.IsWindows
            ? new ProcessStartInfo(directory) { UseShellExecute = true }
            : XdgOpen(directory);
        try
        {
            starter.Start(startInfo);
        }
        catch (Win32Exception e)
        {
            throw new EditorLaunchException(EditorFailureKind.Unavailable, $"The folder could not be opened: {e.Message}", e);
        }
    }

    private ProcessStartInfo XdgOpen(string directory)
    {
        var xdgOpen = locator.FindOnPath("xdg-open")
            ?? throw new EditorLaunchException(EditorFailureKind.Unavailable, "xdg-open is not installed, so folders cannot be opened.");
        return new ProcessStartInfo(xdgOpen) { UseShellExecute = false, ArgumentList = { directory } };
    }
}
