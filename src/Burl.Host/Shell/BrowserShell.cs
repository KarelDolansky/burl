using System.Diagnostics;
using Burl.Host.Cli;

namespace Burl.Host.Shell;

/// <summary><c>--browser</c> mode: opens the default browser and serves until Ctrl+C.</summary>
internal sealed class BrowserShell(IHostApplicationLifetime lifetime, LaunchOptions options) : IAppShell, IFolderPicker
{
    public bool IsAvailable => false;

    public Task<string?> PickFolderAsync(string title) =>
        throw new InvalidOperationException("The browser mode has no folder dialog.");

    /// <summary>The open page takes the forwarded launch itself; a browser tab cannot be raised from here.</summary>
    public void Reveal()
    {
    }

    /// <summary>A browser tab is closed by the browser, which asks about unsaved changes itself.</summary>
    public bool Close() => false;

    public void Run(Uri startUrl)
    {
        ArgumentNullException.ThrowIfNull(startUrl);

        if (options.PrintStartUrl)
        {
            Console.WriteLine(startUrl.AbsoluteUri);
        }
        else
        {
            using (Process.Start(new ProcessStartInfo(startUrl.AbsoluteUri) { UseShellExecute = true }))
            {
            }
        }

        Console.WriteLine($"Burl is running at {startUrl.GetLeftPart(UriPartial.Authority)}. Press Ctrl+C to quit.");
        lifetime.ApplicationStopping.WaitHandle.WaitOne();
    }
}
