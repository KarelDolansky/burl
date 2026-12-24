using Burl.Host.Integration;
using Microsoft.Win32;

namespace Burl.Host.Tests.Integration;

/// <summary>Runs against a scratch key that stands in for HKEY_CURRENT_USER (Windows only).</summary>
public sealed class WindowsIntegrationTests : IDisposable
{
    private const string Executable = @"C:\Users\Alice Example\AppData\Local\Burl\current\burl.exe";
    private readonly string _scratch = $@"Software\Burl.Tests\{Guid.NewGuid():N}";

    public void Dispose()
    {
        if (OperatingSystem.IsWindows())
        {
            Registry.CurrentUser.DeleteSubKeyTree(_scratch, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public void Install_adds_the_directory_to_path_and_the_folder_menu_and_uninstall_removes_both()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var root = Registry.CurrentUser.CreateSubKey(_scratch);
        using (var environment = root.CreateSubKey("Environment"))
        {
            environment.SetValue("Path", @"%USERPROFILE%\bin", RegistryValueKind.ExpandString);
        }

        var broadcasts = 0;
        var integration = new WindowsIntegration(root, () => broadcasts++);

        integration.Install(Executable);
        integration.Install(Executable);

        using (var environment = root.OpenSubKey("Environment")!)
        {
            environment.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames)
                .ShouldBe(@"%USERPROFILE%\bin;C:\Users\Alice Example\AppData\Local\Burl\current");
            environment.GetValueKind("Path").ShouldBe(RegistryValueKind.ExpandString);
        }

        broadcasts.ShouldBe(1);
        foreach (var parent in WindowsIntegration.MenuParents)
        {
            using var menu = root.OpenSubKey($@"{parent}\{WindowsIntegration.MenuKeyName}")!;
            menu.GetValue(string.Empty).ShouldBe(WindowsIntegration.MenuText);
            using var command = menu.OpenSubKey("command")!;
            command.GetValue(string.Empty).ShouldBe($"\"{Executable}\" \"%V.\"");
        }

        integration.Uninstall(Executable);

        using (var environment = root.OpenSubKey("Environment")!)
        {
            environment.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames).ShouldBe(@"%USERPROFILE%\bin");
        }

        broadcasts.ShouldBe(2);
        foreach (var parent in WindowsIntegration.MenuParents)
        {
            root.OpenSubKey($@"{parent}\{WindowsIntegration.MenuKeyName}").ShouldBeNull();
        }
    }
}
