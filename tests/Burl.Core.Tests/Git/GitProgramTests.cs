using Burl.Core.Git;
using Burl.Core.Processes;
using Burl.Testing;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Burl.Core.Tests.Git;

public sealed class GitProgramTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("burl-git-program-");

    public void Dispose() => _root.Delete(recursive: true);

    [Theory]
    [InlineData("cmd", "mingw64")]
    [InlineData("bin", "ucrt64")]
    [InlineData("cmd", "clangarm64")]
    public void OnWindows_StartsTheGitBehindTheLauncher(string launcher, string system)
    {
        CreateGit(launcher);
        var git = CreateGit(system, "bin");

        Program(isWindows: true, launcher).Locate().ShouldBe(new GitProgram.Located(git, IsBehindLauncher: true));
    }

    [Fact]
    public void OnWindows_PrefersTheSystemOfNewerReleases()
    {
        CreateGit("cmd");
        CreateGit("mingw64", "bin");
        var git = CreateGit("ucrt64", "bin");

        Program(isWindows: true, "cmd").Locate()!.Path.ShouldBe(git);
    }

    [Fact]
    public void OnWindows_AGitWithoutALauncherIsStartedAsItIs()
    {
        var git = CreateGit("mingw64", "bin");

        Program(isWindows: true, "mingw64", "bin").Locate().ShouldBe(new GitProgram.Located(git, IsBehindLauncher: false));
    }

    [Fact]
    public void ElsewhereThereIsNoLauncher()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Programs have no extension there.");
        var git = TestProgram.Create(_root.CreateSubdirectory("bin").FullName, "git");
        CreateGit("mingw64", "bin");

        Program(isWindows: false, "bin").Locate().ShouldBe(new GitProgram.Located(git, IsBehindLauncher: false));
    }

    [Fact]
    public void FindsAGitThatIsInstalledOrMovedLater()
    {
        _root.CreateSubdirectory("cmd");
        var program = Program(isWindows: true, "cmd");
        program.Locate().ShouldBeNull();

        CreateGit("cmd");
        var old = CreateGit("mingw64", "bin");
        program.Locate()!.Path.ShouldBe(old);
        File.Delete(old);
        var current = CreateGit("ucrt64", "bin");

        program.Locate()!.Path.ShouldBe(current);
    }

    private string CreateGit(params string[] directories)
    {
        var path = Path.Combine([Directory.CreateDirectory(Path.Combine([_root.FullName, .. directories])).FullName, "git.exe"]);
        File.WriteAllText(path, "MZ");
        return path;
    }

    private GitProgram Program(bool isWindows, params string[] onPath)
    {
        var environment = Substitute.For<ISystemEnvironment>();
        environment.IsWindows.Returns(isWindows);
        environment.GetVariable("PATH").Returns(Path.Combine([_root.FullName, .. onPath]));
        return new GitProgram(Options.Create(new GitOptions()), environment, new ExecutableLocator(environment));
    }
}
