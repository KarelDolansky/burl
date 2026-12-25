using System.Drawing;
using Burl.Host.Features.App;
using Burl.Host.Features.AppState;
using Photino.NET;

namespace Burl.Host.Shell;

/// <summary>Native window: WebView2 on Windows, WebKitGTK on Linux. Must run on the main thread.</summary>
internal sealed partial class PhotinoShell(
    IHostApplicationLifetime lifetime,
    IHostEnvironment environment,
    WindowCloseGuard closeGuard,
    AppStateStore appState,
    ILogger<PhotinoShell> logger)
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
            if (OperatingSystem.IsLinux() && !LinuxDisplay.CanOpen())
            {
                throw new ShellUnavailableException(LinuxDisplay.Help);
            }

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
        var saved = appState.GetWindowAsync(CancellationToken.None).GetAwaiter().GetResult();
        var tracker = new WindowPlacementTracker();

        // Photino's own console log echoes every call, including the start URL with the session token.
        var window = new PhotinoWindow { LogVerbosity = environment.IsDevelopment() ? 2 : 0 }
            .SetTitle("Burl")
            .SetIconFile(AppIcon.WindowIconPath)
            .SetUseOsDefaultSize(false)
            .SetDevToolsEnabled(environment.IsDevelopment())
            .SetContextMenuEnabled(environment.IsDevelopment())
            .RegisterWindowClosingHandler((_, _) => !closeGuard.AllowClose());

        if (saved is null)
        {
            window.SetSize(WindowPlacement.DefaultWidth, WindowPlacement.DefaultHeight).Center();
        }
        else
        {
            window
                .SetUseOsDefaultLocation(false)
                .SetSize(saved.Width, saved.Height)
                .SetLocation(new Point(saved.Left, saved.Top))
                .SetMaximized(saved.Maximized);
        }

        void Track() => tracker.Update(new Rectangle(window.Location, window.Size), window.Maximized, window.Minimized);

        // Stopping the application (smoke test, Ctrl+C, a server that cannot start) closes the window on its own thread.
        var stopping = default(CancellationTokenRegistration);

        window
            .RegisterWindowCreatedHandler((_, _) =>
            {
                // Before this moment nothing can be asked of the window.
                _window = window;
                stopping = lifetime.ApplicationStopping.Register(() =>
                {
                    closeGuard.Confirm();
                    window.Invoke(window.Close);
                });
                if (saved is null)
                {
                    Track();
                }
                else
                {
                    tracker.Start(FitToMonitors(window, saved));
                }
            })
            .RegisterSizeChangedHandler((_, _) => Track())
            .RegisterLocationChangedHandler((_, _) => Track())
            .RegisterMaximizedHandler((_, _) => Track())
            .RegisterRestoredHandler((_, _) => Track())
            .Load(startUrl);

        try
        {
            window.WaitForClose();
        }
        finally
        {
            _window = null;
            stopping.Dispose();
        }

        SavePlacement(tracker.Placement);
        lifetime.StopApplication();
    }

    /// <summary>Moves a window restored outside the current monitors back to the default place; returns where it is.</summary>
    private static WindowPlacement FitToMonitors(PhotinoWindow window, WindowPlacement saved)
    {
        var fitted = saved.FitTo([.. window.Monitors.Select(monitor => monitor.WorkArea)])
            ?? WindowPlacement.Centered(window.MainMonitor.WorkArea) with { Maximized = saved.Maximized };
        if (fitted != saved)
        {
            window.SetMaximized(fitted.Maximized).SetSize(fitted.Width, fitted.Height).SetLocation(new Point(fitted.Left, fitted.Top));
        }

        return fitted;
    }

    private void SavePlacement(WindowPlacement? placement)
    {
        if (placement is null)
        {
            return;
        }

        try
        {
            appState.SaveWindowAsync(placement, CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogPlacementNotSaved(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The window placement cannot be saved.")]
    private static partial void LogPlacementNotSaved(ILogger logger, Exception exception);
}
