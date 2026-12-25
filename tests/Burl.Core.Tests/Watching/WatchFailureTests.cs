using Burl.Core.Watching;

namespace Burl.Core.Tests.Watching;

public sealed class WatchFailureTests
{
    private const int Enospc = 28;
    private const int Emfile = 24;

    [Fact]
    public void From_ExhaustedWatchLimitOnLinuxSuggestsTheSysctlCommand()
    {
        var failure = WatchFailure.From(new IOException("watch limit reached", Enospc), setting => setting == "fs.inotify.max_user_watches" ? "8192" : null);

        if (OperatingSystem.IsLinux())
        {
            failure.Kind.ShouldBe(WatchFailureKind.WatchLimit);
            failure.Setting.ShouldBe("fs.inotify.max_user_watches");
            failure.CurrentLimit.ShouldBe(8192);
            failure.SuggestedLimit.ShouldBe(524_288);
            failure.Command.ShouldBe("sudo sysctl -w fs.inotify.max_user_watches=524288");
            failure.PersistentCommand.ShouldBe("echo fs.inotify.max_user_watches=524288 | sudo tee /etc/sysctl.d/60-burl-inotify.conf");
        }
        else
        {
            failure.Kind.ShouldBe(WatchFailureKind.Unavailable);
            failure.Command.ShouldBeNull();
        }
    }

    [Fact]
    public void From_SuggestsTwiceAnAlreadyHighLimit()
    {
        var failure = WatchFailure.From(new IOException("instance limit reached", Emfile), _ => "4096");

        if (OperatingSystem.IsLinux())
        {
            failure.Kind.ShouldBe(WatchFailureKind.InstanceLimit);
            failure.Setting.ShouldBe("fs.inotify.max_user_instances");
            failure.SuggestedLimit.ShouldBe(8192);
        }
        else
        {
            failure.Kind.ShouldBe(WatchFailureKind.Unavailable);
        }
    }

    [Theory]
    [InlineData("8192", false)]
    [InlineData("4096", false)]
    [InlineData("8193", true)]
    [InlineData(null, false)]
    public void IsLimitRaised_ComparesWithTheLimitOfTheFailure(string? now, bool raised)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Only Linux has these limits.");
        var failure = WatchFailure.From(new IOException("watch limit reached", Enospc), _ => "8192");

        failure.IsLimitRaised(_ => now).ShouldBe(raised);
    }

    [Fact]
    public void From_OtherErrorsHaveNoCommand()
    {
        var failure = WatchFailure.From(new UnauthorizedAccessException("denied"), _ => "8192");

        failure.ShouldBe(new WatchFailure(WatchFailureKind.Unavailable, "denied", null, null, null));
        failure.Command.ShouldBeNull();
        failure.PersistentCommand.ShouldBeNull();
    }
}
