namespace Burl.Host.Shell;

/// <summary>The app icon files next to the executable (docs/design.md, Icon).</summary>
internal static class AppIcon
{
    public static string Directory => Path.Combine(AppContext.BaseDirectory, "Assets");

    /// <summary>The window icon: ICO on Windows, PNG elsewhere.</summary>
    public static string WindowIconPath =>
        Path.Combine(Directory, OperatingSystem.IsWindows() ? "burl.ico" : "burl-256.png");
}
