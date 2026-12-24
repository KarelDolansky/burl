using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Burl.Host.Shell;

/// <summary>Reports why a launch failed: on stderr, and in a message box when the process has no console.</summary>
internal static partial class LaunchErrors
{
    private const uint MessageBoxIconError = 0x10;

    /// <summary>Reports an error nobody expected; stderr also gets where it happened.</summary>
    public static void Report(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        Console.Error.WriteLine(exception);
        Report($"something unexpected went wrong. {exception.Message}");
    }

    public static void Report(string message)
    {
        Console.Error.WriteLine($"burl: {message}");
        if (WindowExecutable.IsCurrentProcess && OperatingSystem.IsWindows())
        {
            _ = MessageBoxW(IntPtr.Zero, message, "Burl", MessageBoxIconError);
        }
    }

    [SupportedOSPlatform("windows")]
    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(IntPtr owner, string text, string caption, uint type);
}
