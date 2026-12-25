using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Burl.Host.Shell;

/// <summary>
/// The terminal Burl was started from. ssh, ssh-keygen and hooks that git runs open <c>/dev/tty</c> to ask something;
/// the user looks at the window and would wait for an operation that waits for them. Without a controlling terminal
/// these programs fail and say so, as they do when Burl is started from the menu.
/// </summary>
internal static partial class ControllingTerminal
{
    private const ulong GiveUpRequest = 0x5422;

    /// <summary>
    /// Gives the terminal up for this process and those it starts. Ctrl+C and closing the terminal still end Burl: they
    /// reach it by its process group. The leader of the session keeps the terminal, giving it up would hang up itself.
    /// </summary>
    [SupportedOSPlatform("linux")]
    public static void GiveUp()
    {
        if (GetSessionId(0) == Environment.ProcessId)
        {
            return;
        }

        try
        {
            using var terminal = File.OpenHandle("/dev/tty", FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            _ = ControlTerminal(terminal, GiveUpRequest);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // There is none.
        }
    }

    [LibraryImport("libc", EntryPoint = "getsid")]
    private static partial int GetSessionId(int process);

    /// <summary>ioctl(2) with TIOCNOTTY, which takes no argument.</summary>
    [LibraryImport("libc", EntryPoint = "ioctl")]
    private static partial int ControlTerminal(SafeFileHandle terminal, ulong request);
}
