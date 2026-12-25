using System.CommandLine;
using Burl.Host.Cli;
using Burl.Host.Hosting;
using Burl.Host.Integration;
using Burl.Host.Shell;
using Velopack;

namespace Burl.Host;

public static class Program
{
    // Photino requires a single-threaded apartment on Windows (WebView2 is a COM component).
    [STAThread]
    public static int Main(string[] args)
    {
        // First: an install, uninstall or update run of Velopack ends here, before any window or server starts.
        var velopack = VelopackApp.Build();
        if (OperatingSystem.IsWindows())
        {
            InstallHooks.Register(velopack);
        }

        velopack.Run();
        try
        {
            return BurlCommandLine.Create(options => BurlLauncher.Run(options, args), DesktopIntegrationCommand.Run)
                .Parse(args)
                .Invoke(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
        }
        catch (Exception ex)
        {
            LaunchErrors.Report(ex);
            return 1;
        }
    }
}
