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

    [Theory]
    [InlineData("ProgramFiles", "")]
    [InlineData("LOCALAPPDATA", "Programs")]
    public void OnWindows_FindsAnInstallationThatIsNotOnPath(string variable, string directory)
    {
        CreateGit(directory, "Git", "cmd");
        var git = CreateGit(directory, "Git", "mingw64", "bin");
        var environment = Environment(isWindows: true);
        environment.GetVariable(variable).Returns(_root.FullName);

        Program(environment, "git").Locate().ShouldBe(new GitProgram.Located(git, IsBehindLauncher: true));
        Program(environment, "other-git").Locate().ShouldBeNull();
    }

    private string CreateGit(params string[] directories)
    {
        var path = Path.Combine([Directory.CreateDirectory(Path.Combine([_root.FullName, .. directories])).FullName, "git.exe"]);
        File.WriteAllText(path, "MZ");
        return path;
    }

    private GitProgram Program(bool isWindows, params string[] onPath) => Program(Environment(isWindows, onPath), "git");

    private static GitProgram Program(ISystemEnvironment environment, string executable) =>
        new(Options.Create(new GitOptions { ExecutablePath = executable }), environment, new ExecutableLocator(environment));

    private ISystemEnvironment Environment(bool isWindows, params string[] onPath)
    {
        var environment = Substitute.For<ISystemEnvironment>();
        environment.IsWindows.Returns(isWindows);
        environment.GetVariable("PATH").Returns(onPath.Length == 0 ? string.Empty : Path.Combine([_root.FullName, .. onPath]));
        return environment;
    }
}
