using System.Diagnostics;

namespace Burl.Host.Shell;

/// <summary><c>--browser</c> mode: opens the default browser and serves until Ctrl+C.</summary>
internal sealed class BrowserShell(IHostApplicationLifetime lifetime) : IAppShell
{
    public void Run(Uri startUrl)
    {
        ArgumentNullException.ThrowIfNull(startUrl);

        using (Process.Start(new ProcessStartInfo(startUrl.AbsoluteUri) { UseShellExecute = true }))
        {
        }

        Console.WriteLine($"Burl is running at {startUrl.GetLeftPart(UriPartial.Authority)}. Press Ctrl+C to quit.");
        lifetime.ApplicationStopping.WaitHandle.WaitOne();
    }
}
