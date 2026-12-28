using System.Drawing;
using Burl.Host.Features.App;
using Burl.Host.Features.AppState;
using Burl.Host.Features.Settings;
using Photino.NET;

namespace Burl.Host.Shell;

/// <summary>Native window: WebView2 on Windows, WebKitGTK on Linux. Must run on the main thread.</summary>
internal sealed partial class PhotinoShell(
    IHostApplicationLifetime lifetime,
    IHostEnvironment environment,
    WindowCloseGuard closeGuard,
    AppStateStore appState,
    SettingsStore settings,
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

    public bool IsOnWayland => OperatingSystem.IsLinux() && LinuxDisplay.IsWayland;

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
            if (OperatingSystem.IsLinux() && !LinuxDisplay.CanOpen(preferX11: RemembersMonitor()))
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

    private bool RemembersMonitor() =>
        Read(() => settings.GetAsync(CancellationToken.None))?.Preferences.RememberMonitor ?? false;

    /// <summary>What a file of the user says, or <see langword="null"/> when it cannot be read: the window opens all the same.</summary>
    private T? Read<T>(Func<Task<T>> read)
    {
        try
        {
            return read().GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogFileNotRead(logger, ex);
            return default;
        }
    }

    private void ShowWindow(Uri startUrl)
    {
        var saved = Read(() => appState.GetWindowAsync(CancellationToken.None));
        var tracker = new WindowPlacementTracker();
        var hasPositions = !OperatingSystem.IsLinux() || LinuxDisplay.HasPositions();

        // A window that is maximised before it is shown opens on the main monitor under X11, whatever its position.
        var maximizesWhenShown = OperatingSystem.IsLinux() && saved is { Maximized: true };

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
                .SetMaximized(saved.Maximized && !maximizesWhenShown);
        }

        // Events of the window's creation come before its monitors can be read, and those of maximising it can report the
        // new position before the new state.
        var isSettled = false;

        void Track()
        {
            if (isSettled)
            {
                tracker.Update(new Rectangle(window.Location, window.Size), window.Maximized, window.Minimized, hasPositions ? WorkAreas(window) : []);
            }
        }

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
                tracker.Start(FitToMonitors(window, saved ?? PlacementOf(window), hasPositions));
                isSettled = !maximizesWhenShown;
                if (maximizesWhenShown)
                {
                    window.SetMaximized(true);
                }
            })
            .RegisterSizeChangedHandler((_, _) => Track())
            .RegisterLocationChangedHandler((_, _) => Track())
            .RegisterMaximizedHandler((_, _) =>
            {
                isSettled = _window is not null;
                Track();
            })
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

    /// <summary>
    /// Shrinks a window that is larger than its monitor and moves one outside the current monitors to the middle of the
    /// main one; returns where it is. Without positions the system chooses the monitor, so the largest one is the limit.
    /// </summary>
    private static WindowPlacement FitToMonitors(PhotinoWindow window, WindowPlacement placement, bool hasPositions)
    {
        var workAreas = WorkAreas(window);
        if (workAreas.Length == 0)
        {
            return placement;
        }

        var fitted = hasPositions
            ? placement.FitTo(workAreas)
                ?? WindowPlacement.Centered(window.MainMonitor.WorkArea, placement.Width, placement.Height) with { Maximized = placement.Maximized }
            : placement.ShrinkTo(workAreas.MaxBy(area => (long)area.Width * area.Height));
        if (fitted != placement)
        {
            window
                .SetMaximized(false)
                .SetLocation(new Point(fitted.Left, fitted.Top))
                .SetSize(fitted.Width, fitted.Height)
                .SetMaximized(fitted.Maximized);
        }

        return fitted;
    }

    private static WindowPlacement PlacementOf(PhotinoWindow window) =>
        new(window.Left, window.Top, window.Width, window.Height, window.Maximized);

    private static Rectangle[] WorkAreas(PhotinoWindow window) =>
        [.. window.Monitors.Select(monitor => monitor.WorkArea).Where(area => area is { Width: > 0, Height: > 0 })];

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

    [LoggerMessage(Level = LogLevel.Warning, Message = "A file for the start of the window cannot be read, so its defaults are used.")]
    private static partial void LogFileNotRead(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The window placement cannot be saved.")]
    private static partial void LogPlacementNotSaved(ILogger logger, Exception exception);
}
