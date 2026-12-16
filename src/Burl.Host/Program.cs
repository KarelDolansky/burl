using Burl.Host.Cli;
using Burl.Host.Hosting;

namespace Burl.Host;

public static class Program
{
    // Photino requires a single-threaded apartment on Windows (WebView2 is a COM component).
    [STAThread]
    public static int Main(string[] args) => BurlCommandLine.Create(BurlLauncher.Run).Parse(args).Invoke();
}
