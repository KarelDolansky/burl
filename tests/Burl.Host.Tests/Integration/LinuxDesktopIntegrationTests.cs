using Burl.Host.Integration;
using Burl.Testing;

namespace Burl.Host.Tests.Integration;

/// <summary>Runs in a scratch home directory (Linux only).</summary>
public sealed class LinuxDesktopIntegrationTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("burl-home-").FullName;

    public void Dispose() => TestDirectory.Delete(_home);

    private string AppImage => Path.Combine(_home, "Apps $pecial", "Burl.AppImage");

    private LinuxDesktopIntegration Create(string? appImage = null)
    {
        if (!OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException();
        }

        appImage ??= AppImage;
        Directory.CreateDirectory(Path.GetDirectoryName(appImage)!);
        File.WriteAllText(appImage, "app");
        var icon = Path.Combine(_home, "icon.png");
        File.WriteAllBytes(icon, [137, 80, 78, 71]);
        return new LinuxDesktopIntegration(appImage, Path.Combine(_home, ".local", "bin"), Path.Combine(_home, ".local", "share"), icon);
    }

    [Fact]
    public void Integrate_links_the_command_and_writes_the_menu_entry_and_file_manager_actions()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var integration = Create();

        var written = integration.Install();

        written.Count.ShouldBe(5);
        new FileInfo(integration.CommandLink).LinkTarget.ShouldBe(AppImage);
        File.ReadAllBytes(integration.IconFile).ShouldBe([137, 80, 78, 71]);
        var exec = $"Exec=\"{AppImage.Replace("$", "\\\\$", StringComparison.Ordinal)}\" %f";
        File.ReadAllLines(integration.DesktopFile).ShouldContain(exec);
        File.ReadAllLines(integration.DesktopFile).ShouldContain("MimeType=inode/directory;");
        File.ReadAllLines(integration.DolphinServiceMenu).ShouldContain(exec);
        File.ReadAllText(integration.NautilusScript).ShouldContain($"exec '{AppImage}' \"${{1:-.}}\"");
        File.GetUnixFileMode(integration.NautilusScript).HasFlag(UnixFileMode.UserExecute).ShouldBeTrue();
        File.GetUnixFileMode(integration.DesktopFile).HasFlag(UnixFileMode.UserExecute).ShouldBeFalse();
    }

    [Fact]
    public void Integrating_again_replaces_the_files_and_unintegrate_removes_them()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var integration = Create();
        integration.Install();
        integration.Install();

        var removed = integration.Uninstall();

        removed.Count.ShouldBe(5);
        File.Exists(integration.CommandLink).ShouldBeFalse();
        Directory.EnumerateFiles(Path.Combine(_home, ".local"), "*", SearchOption.AllDirectories).ShouldBeEmpty();
        File.Exists(AppImage).ShouldBeTrue();
        integration.Uninstall().ShouldBeEmpty();
    }

    [Fact]
    public void Integrate_does_not_replace_another_burl_command()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var integration = Create();
        Directory.CreateDirectory(Path.GetDirectoryName(integration.CommandLink)!);
        File.WriteAllText(integration.CommandLink, "#!/bin/sh\n");

        Should.Throw<InvalidOperationException>(integration.Install);

        File.ReadAllText(integration.CommandLink).ShouldBe("#!/bin/sh\n");
        integration.Uninstall();
        File.Exists(integration.CommandLink).ShouldBeTrue();
    }

    [Fact]
    public void Integrate_keeps_a_link_to_another_program()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var integration = Create();
        Directory.CreateDirectory(Path.GetDirectoryName(integration.CommandLink)!);
        File.CreateSymbolicLink(integration.CommandLink, "/opt/other/burl");

        Should.Throw<InvalidOperationException>(integration.Install);

        integration.Uninstall().ShouldBeEmpty();
        new FileInfo(integration.CommandLink).LinkTarget.ShouldBe("/opt/other/burl");
    }

    [Fact]
    public void Integrate_replaces_its_own_link_after_the_app_image_moved()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        Create().Install();
        var moved = Path.Combine(_home, "Burl 100%.AppImage");
        File.Move(AppImage, moved);
        var integration = Create(moved);

        integration.Install();

        new FileInfo(integration.CommandLink).LinkTarget.ShouldBe(moved);
        integration.Uninstall().Count.ShouldBe(5);
    }

    [Theory]
    [InlineData("/opt/50%/Burl.AppImage", "\"/opt/50%%/Burl.AppImage\"")]
    [InlineData("/opt/Burl.AppImage", "\"/opt/Burl.AppImage\"")]
    [InlineData("/home/a b/x\"y`z$w\\v", "\"/home/a b/x\\\\\"y\\\\`z\\\\$w\\\\\\\\v\"")]
    public void Exec_paths_are_quoted_and_escaped_for_desktop_entries(string path, string expected)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        LinuxDesktopIntegration.DesktopEntryExec(path).ShouldBe(expected);
    }
}
