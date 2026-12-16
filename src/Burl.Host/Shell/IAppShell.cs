namespace Burl.Host.Shell;

/// <summary>Shows the UI. <see cref="Run"/> blocks until the UI closes or the application stops.</summary>
internal interface IAppShell
{
    void Run(Uri startUrl);
}
