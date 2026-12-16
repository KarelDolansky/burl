using System.Text;
using Burl.Core.Git;
using Burl.Core.Tests.Infrastructure;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Burl.Core.Tests.Git;

public sealed class GitEnvironmentTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GetCapabilitiesAsync_DetectsTheInstalledGit()
    {
        var capabilities = await new GitEnvironment(Runners.Create()).GetCapabilitiesAsync(Token);

        capabilities.Version.ShouldBeGreaterThanOrEqualTo(GitVersion.Minimum);
    }

    [Fact]
    public async Task GetCapabilitiesAsync_RunsGitOnce()
    {
        var runner = Substitute.For<IGitRunner>();
        runner.RunAsync(Arg.Any<GitRequest>(), Arg.Any<CancellationToken>()).Returns(VersionOutput("2.45.1"));
        var environment = new GitEnvironment(runner);

        await environment.GetCapabilitiesAsync(Token);
        await environment.GetCapabilitiesAsync(Token);

        await runner.Received(1).RunAsync(Arg.Is<GitRequest>(r => r.Subcommand == "version"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task GetCapabilitiesAsync_RejectsGitOlderThanTheMinimum()
    {
        var runner = Substitute.For<IGitRunner>();
        runner.RunAsync(Arg.Any<GitRequest>(), Arg.Any<CancellationToken>()).Returns(VersionOutput("2.29.3"));

        var exception = await Should.ThrowAsync<GitUnavailableException>(() => new GitEnvironment(runner).GetCapabilitiesAsync(Token));

        exception.Message.ShouldContain("2.29.3");
        exception.Message.ShouldContain(GitVersion.Minimum.ToString());
    }

    [Fact]
    public async Task GetCapabilitiesAsync_RetriesAfterAFailedDetection()
    {
        var runner = Substitute.For<IGitRunner>();
        runner.RunAsync(Arg.Any<GitRequest>(), Arg.Any<CancellationToken>())
            .Returns(_ => throw new GitUnavailableException("git not found"), _ => VersionOutput("2.45.1"));
        var environment = new GitEnvironment(runner);

        await Should.ThrowAsync<GitUnavailableException>(() => environment.GetCapabilitiesAsync(Token));
        var capabilities = await environment.GetCapabilitiesAsync(Token);

        capabilities.Version.ShouldBe(new GitVersion(2, 45, 1));
    }

    private static Task<GitResult> VersionOutput(string version) =>
        Task.FromResult(new GitResult(0, Encoding.UTF8.GetBytes($"git version {version}\n"), string.Empty));
}
