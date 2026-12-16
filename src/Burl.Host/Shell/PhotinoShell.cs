using Photino.NET;

namespace Burl.Host.Shell;

/// <summary>Native window: WebView2 on Windows, WebKitGTK on Linux. Must run on the main thread.</summary>
internal sealed class PhotinoShell(IHostApplicationLifetime lifetime, IHostEnvironment environment) : IAppShell
{
    public void Run(Uri startUrl)
    {
        ArgumentNullException.ThrowIfNull(startUrl);

        // Photino's own console log echoes every call, including the start URL with the session token.
        var window = new PhotinoWindow { LogVerbosity = environment.IsDevelopment() ? 2 : 0 }
            .SetTitle("Burl")
            .SetUseOsDefaultSize(false)
            .SetSize(1400, 900)
            .Center()
            .SetDevToolsEnabled(environment.IsDevelopment())
            .SetContextMenuEnabled(environment.IsDevelopment())
            .Load(startUrl);

        // Stopping the application (smoke test, Ctrl+C) closes the window on its own thread.
        var stopping = lifetime.ApplicationStopping.Register(() => window.Invoke(window.Close));
        try
        {
            window.WaitForClose();
        }
        finally
        {
            stopping.Dispose();
        }

        lifetime.StopApplication();
    }
}
