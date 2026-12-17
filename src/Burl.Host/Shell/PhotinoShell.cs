using Burl.Host.Features.App;
using Photino.NET;

namespace Burl.Host.Shell;

/// <summary>Native window: WebView2 on Windows, WebKitGTK on Linux. Must run on the main thread.</summary>
internal sealed class PhotinoShell(IHostApplicationLifetime lifetime, IHostEnvironment environment, WindowCloseGuard closeGuard)
    : IAppShell, IFolderPicker
{
    internal const string LinuxDependencyHelp =
        "Burl needs WebKitGTK 4.1 and libnotify.\n"
        + "  Debian/Ubuntu: sudo apt install libwebkit2gtk-4.1-0 libnotify4\n"
        + "  Fedora:        sudo dnf install webkit2gtk4.1 libnotify";

    internal const string WindowsDependencyHelp =
        "Burl needs the Microsoft Edge WebView2 runtime: https://developer.microsoft.com/microsoft-edge/webview2/";

    private volatile PhotinoWindow? _window;

    public bool IsAvailable => _window is not null;

    public async Task<string?> PickFolderAsync(string title)
    {
        var window = _window ?? throw new InvalidOperationException("The window is not open.");
        var chosen = await window.ShowOpenFolderAsync(title, multiSelect: false);
        return chosen is [var path, ..] && !string.IsNullOrEmpty(path) ? path : null;
    }

    /// <summary>Restores a minimised window. Raising it above other windows is the window manager's decision.</summary>
    public void Reveal()
    {
        var window = _window;
        window?.Invoke(() =>
        {
            if (window.Minimized)
            {
                window.SetMinimized(false);
            }
        });
    }

    public bool Close()
    {
        var window = _window;
        if (window is null)
        {
            return false;
        }

        closeGuard.Confirm();
        window.Invoke(window.Close);
        return true;
    }

    public void Run(Uri startUrl)
    {
        ArgumentNullException.ThrowIfNull(startUrl);

        try
        {
            ShowWindow(startUrl);
        }
        catch (Exception ex) when (ex is DllNotFoundException || ex.InnerException is DllNotFoundException)
        {
            // Photino wraps native load failures in ApplicationException; the inner message names the missing library.
            var detail = (ex as DllNotFoundException ?? ex.InnerException)!.Message;
            var help = OperatingSystem.IsWindows() ? WindowsDependencyHelp : LinuxDependencyHelp;
            throw new ShellUnavailableException($"{help}\n\nDetails: {detail}", ex);
        }
    }

    private void ShowWindow(Uri startUrl)
    {
        // Photino's own console log echoes every call, including the start URL with the session token.
        var window = new PhotinoWindow { LogVerbosity = environment.IsDevelopment() ? 2 : 0 }
            .SetTitle("Burl")
            .SetIconFile(AppIcon.WindowIconPath)
            .SetUseOsDefaultSize(false)
            .SetSize(1400, 900)
            .Center()
            .SetDevToolsEnabled(environment.IsDevelopment())
            .SetContextMenuEnabled(environment.IsDevelopment())
            .RegisterWindowClosingHandler((_, _) => !closeGuard.AllowClose())
            .Load(startUrl);

        // Stopping the application (smoke test, Ctrl+C) closes the window on its own thread.
        var stopping = lifetime.ApplicationStopping.Register(() =>
        {
            closeGuard.Confirm();
            window.Invoke(window.Close);
        });
        _window = window;
        try
        {
            window.WaitForClose();
        }
        finally
        {
            _window = null;
            stopping.Dispose();
        }

        lifetime.StopApplication();
    }
}
