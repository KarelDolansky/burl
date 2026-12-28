using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Burl.Host.Shell;

/// <summary>
/// The display the window opens on. When Photino starts GTK and there is none, for example in an ssh session, GTK ends the
/// process at once and does not say what to do.
/// </summary>
[SupportedOSPlatform("linux")]
internal static partial class LinuxDisplay
{
    internal const string Help =
        "There is no display to open it on (DISPLAY, WAYLAND_DISPLAY). burl --browser serves the UI to a browser instead.";

    public static bool IsWayland => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

    /// <summary>Starts GTK as Photino does right after, on the thread of the window.</summary>
    /// <param name="preferX11">
    /// Opens the window through X11 in a Wayland session too, when the session offers it: Wayland does not let an
    /// application read or set the position of its window. The user's <c>GDK_BACKEND</c> comes first.
    /// </param>
    /// <exception cref="DllNotFoundException">GTK is not installed.</exception>
    public static bool CanOpen(bool preferX11)
    {
        if (preferX11)
        {
            GdkSetAllowedBackends("x11,*");
        }

        // Must be the first call of Xlib, which GTK makes, when several threads use it.
        _ = XInitThreads();
        return GtkInitCheck(IntPtr.Zero, IntPtr.Zero);
    }

    [LibraryImport("libX11.so.6")]
    private static partial int XInitThreads();

    [LibraryImport("libgdk-3.so.0", EntryPoint = "gdk_set_allowed_backends", StringMarshalling = StringMarshalling.Utf8)]
    private static partial void GdkSetAllowedBackends(string backends);

    [LibraryImport("libgtk-3.so.0", EntryPoint = "gtk_init_check")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GtkInitCheck(IntPtr argc, IntPtr argv);
}
