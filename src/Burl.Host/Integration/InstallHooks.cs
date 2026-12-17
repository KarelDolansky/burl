using System.Runtime.Versioning;
using Velopack;

namespace Burl.Host.Integration;

/// <summary>Velopack's install and uninstall hooks on Windows (plan 3.1).</summary>
[SupportedOSPlatform("windows")]
internal static class InstallHooks
{
    public static void Register(VelopackApp app) =>
        app.OnAfterInstallFastCallback(_ => WindowsIntegration.ForCurrentUser().Install(Executable))
            .OnBeforeUninstallFastCallback(_ => WindowsIntegration.ForCurrentUser().Uninstall(Executable));

    private static string Executable =>
        Environment.ProcessPath ?? throw new InvalidOperationException("The path of the running executable is unknown.");
}
