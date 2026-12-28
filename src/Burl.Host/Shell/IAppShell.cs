namespace Burl.Host.Shell;

/// <summary>Shows the UI. <see cref="Run"/> blocks until the UI closes or the application stops.</summary>
internal interface IAppShell
{
    void Run(Uri startUrl);

    /// <summary>Brings the UI back after a forwarded launch, as far as the platform allows.</summary>
    void Reveal();

    /// <summary>Closes the window without asking again; <see langword="false"/> when there is no window to close.</summary>
    bool Close();

    /// <summary>A window in a Wayland session, which knows its monitor only when it goes through X11.</summary>
    bool IsOnWayland { get; }
}
