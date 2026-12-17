using Burl.Host.Shell;

namespace Burl.Host.Tests.Shell;

public sealed class AppIconTests
{
    [Fact]
    public void The_window_icon_is_copied_next_to_the_executable()
    {
        File.Exists(AppIcon.WindowIconPath).ShouldBeTrue(AppIcon.WindowIconPath);
        File.Exists(Path.Combine(AppIcon.Directory, "burl.ico")).ShouldBeTrue();
        File.Exists(Path.Combine(AppIcon.Directory, "burl-256.png")).ShouldBeTrue();
    }
}
