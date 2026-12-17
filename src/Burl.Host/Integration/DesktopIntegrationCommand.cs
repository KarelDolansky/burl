namespace Burl.Host.Integration;

/// <summary><c>burl --integrate</c> and <c>burl --unintegrate</c>.</summary>
internal static class DesktopIntegrationCommand
{
    public static int Run(bool integrate, TextWriter output, TextWriter error)
    {
        if (!OperatingSystem.IsLinux())
        {
            error.WriteLine("burl: --integrate and --unintegrate are for the Linux AppImage; the Windows installer integrates Burl itself.");
            return 1;
        }

        try
        {
            var integration = LinuxDesktopIntegration.ForCurrentUser();
            var files = integrate ? integration.Install() : integration.Uninstall();
            output.WriteLine(integrate ? "Burl is integrated:" : files.Count == 0 ? "Nothing to remove." : "Removed:");
            foreach (var file in files)
            {
                output.WriteLine($"  {file}");
            }

            return 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"burl: {ex.Message}");
            return 1;
        }
    }
}
