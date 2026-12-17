namespace Burl.Host.Shell;

/// <summary>
/// On Windows the app has two executables of the same assembly: <c>burl.exe</c> (console subsystem) for terminals and
/// <c>burlw.exe</c> (GUI subsystem, built by the project) for the Start menu, the folder context menu and restarts
/// after an update, which must not open a console window.
/// </summary>
internal static class WindowExecutable
{
    public const string FileName = "burlw.exe";

    public static string PathNextToApp => Path.Combine(AppContext.BaseDirectory, FileName);

    /// <summary>This process is <c>burlw.exe</c>: it has no console, so errors are shown in a message box.</summary>
    public static bool IsCurrentProcess =>
        OperatingSystem.IsWindows()
        && string.Equals(Path.GetFileName(Environment.ProcessPath), FileName, StringComparison.OrdinalIgnoreCase);
}
