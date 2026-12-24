using Burl.Core.Watching;

namespace Burl.Core.Tests.Watching;

public sealed class ChangeNotificationsTests
{
    [Fact]
    public void ALocalDirectoryReportsEveryChange() =>
        ChangeNotifications.AreComplete(Path.GetTempPath()).ShouldBeTrue();

    [Fact]
    public void AnotherKindOfFileSystemDoesNot()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "/proc exists on Linux.");

        ChangeNotifications.AreComplete("/proc").ShouldBeFalse();
    }

    [Theory]
    [InlineData(@"\\server\share\repo")]
    [InlineData(@"\\wsl.localhost\Example\home\user\repo")]
    public void ANetworkPathDoesNot(string path)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Network paths of this form exist on Windows.");

        ChangeNotifications.AreComplete(path).ShouldBeFalse();
    }

    [Fact]
    public void AMissingDirectoryDoesNot()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Windows answers for the drive.");

        ChangeNotifications.AreComplete(Path.Combine(Path.GetTempPath(), "burl-missing-" + Guid.NewGuid().ToString("N"))).ShouldBeFalse();
    }
}
