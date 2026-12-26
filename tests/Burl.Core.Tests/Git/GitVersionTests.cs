using System.Text;
using Burl.Core.Git;
using Burl.Core.Tests.Infrastructure;

namespace Burl.Core.Tests.Git;

public sealed class GitVersionTests
{
    [Fact]
    public async Task TryParse_ReadsTheInstalledGitVersion()
    {
        var result = await Runners.Create().RunAsync(new GitRequest(Path.GetTempPath(), "version"), TestContext.Current.CancellationToken);

        GitVersion.TryParse(Encoding.UTF8.GetString(result.StandardOutput.Span), out var version).ShouldBeTrue();
        version.ShouldBeGreaterThanOrEqualTo(GitVersion.Minimum);
    }

    [Theory]
    [InlineData("")]
    [InlineData("version 2.45.0")]
    [InlineData("git version two")]
    public void TryParse_RejectsUnrecognisedText(string text) =>
        GitVersion.TryParse(text, out _).ShouldBeFalse();

    [Fact]
    public void Comparison_OrdersByMajorMinorPatch()
    {
        new GitVersion(2, 44, 0).ShouldBeGreaterThan(new GitVersion(2, 43, 9));
        new GitVersion(3, 0, 0).ShouldBeGreaterThan(new GitVersion(2, 99, 99));
        (new GitVersion(2, 30, 0) >= GitVersion.Minimum).ShouldBeTrue();
        (new GitVersion(2, 29, 9) < GitVersion.Minimum).ShouldBeTrue();
    }

    [Fact]
    public void Capabilities_FollowTheVersion()
    {
        new GitCapabilities(new GitVersion(2, 40, 1)).AheadBehindFormat.ShouldBeFalse();
        new GitCapabilities(new GitVersion(2, 41, 0)).AheadBehindFormat.ShouldBeTrue();
        new GitCapabilities(new GitVersion(2, 40, 1)).FetchAllKeepsFetchHead.ShouldBeFalse();
        new GitCapabilities(new GitVersion(2, 41, 0)).FetchAllKeepsFetchHead.ShouldBeTrue();
        new GitCapabilities(new GitVersion(2, 43, 0)).NoLazyFetch.ShouldBeFalse();
        new GitCapabilities(new GitVersion(2, 44, 0)).NoLazyFetch.ShouldBeTrue();
        new GitCapabilities(new GitVersion(2, 97, 9)).StashMergesIndex.ShouldBeFalse();
        new GitCapabilities(new GitVersion(2, 98, 0)).StashMergesIndex.ShouldBeTrue();
    }
}
