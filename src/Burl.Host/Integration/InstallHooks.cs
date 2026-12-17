using System.Runtime.Versioning;
using Velopack;
using Velopack.Windows;

namespace Burl.Host.Integration;

/// <summary>Velopack's install, update and uninstall hooks on Windows (plan 3.1); they run in <c>burlw.exe</c>.</summary>
[SupportedOSPlatform("windows")]
internal static class InstallHooks
{
    private const string ConsoleExecutable = "burl.exe";

    public static void Register(VelopackApp app) =>
        app.OnAfterInstallFastCallback(_ => WindowsIntegration.ForCurrentUser().Install(Executable))
            .OnAfterUpdateFastCallback(_ => AfterUpdate())
            .OnBeforeUninstallFastCallback(_ => WindowsIntegration.ForCurrentUser().Uninstall(Executable));

    private static string Executable =>
        Environment.ProcessPath ?? throw new InvalidOperationException("The path of the running executable is unknown.");

    /// <summary>
    /// Points the context menu and the shortcuts of an install from before <c>burlw.exe</c> existed at it. Velopack
    /// keeps a shortcut's target while that file exists, and <c>burl.exe</c> still does.
    /// </summary>
    private static void AfterUpdate()
    {
        WindowsIntegration.ForCurrentUser().Install(Executable);

        var console = Path.Combine(Path.GetDirectoryName(Executable)!, ConsoleExecutable);
        foreach (var folder in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.DesktopDirectory })
        {
            var directory = Environment.GetFolderPath(folder);
            if (!Directory.Exists(directory))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(directory, "*.lnk"))
            {
                using var link = new ShellLink(file);
                if (string.Equals(link.Target, console, StringComparison.OrdinalIgnoreCase))
                {
                    link.Target = Executable;
                    link.IconPath = Executable;
                    link.Save();
                }
            }
        }
    }
}
