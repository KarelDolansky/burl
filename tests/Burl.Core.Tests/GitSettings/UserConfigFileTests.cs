using Burl.Core.Git;
using Burl.Core.GitSettings;
using Burl.Core.Processes;
using Burl.Testing;
using NSubstitute;

namespace Burl.Core.Tests.GitSettings;

public sealed class UserConfigFileTests : IDisposable
{
    private static readonly GitVersion New = new(2, 45, 0);

    private readonly string _home = Directory.CreateTempSubdirectory("burl-home-").FullName;
    private readonly Dictionary<string, string> _variables = new(StringComparer.Ordinal);

    public void Dispose() => TestDirectory.Delete(_home);

    [Fact]
    public void Find_TakesTheOneInTheHomeDirectory_UnlessOnlyTheOtherExists()
    {
        _variables["HOME"] = _home;
        var own = Path.Combine(_home, ".gitconfig");
        var shared = Path.Combine(_home, ".config", "git", "config");
        Find().ShouldBe(own);

        Write(shared);
        Find().ShouldBe(shared);

        Write(own);
        Find().ShouldBe(own);
    }

    [Fact]
    public void Find_LooksInTheConfigDirectoryOfTheUser()
    {
        _variables["HOME"] = _home;
        _variables["XDG_CONFIG_HOME"] = Path.Combine(_home, "settings");
        Write(Path.Combine(_home, ".config", "git", "config"));
        Find().ShouldBe(Path.Combine(_home, ".gitconfig"));

        Write(Path.Combine(_home, "settings", "git", "config"));
        Find().ShouldBe(Path.Combine(_home, "settings", "git", "config"));
    }

    [Fact]
    public void Find_PrefersTheApplicationDataOnWindows()
    {
        _variables["HOME"] = _home;
        _variables["APPDATA"] = Path.Combine(_home, "Roaming");
        var shared = Path.Combine(_home, ".config", "git", "config");
        var roaming = Path.Combine(_home, "Roaming", "Git", "config");
        Write(shared);
        Find(isWindows: true).ShouldBe(shared);

        Write(roaming);
        Find(isWindows: true).ShouldBe(roaming);
        Find().ShouldBe(shared);

        _variables["XDG_CONFIG_HOME"] = Path.Combine(_home, ".config");
        Find(isWindows: true).ShouldBe(shared);

        Write(Path.Combine(_home, ".gitconfig"));
        Find(isWindows: true).ShouldBe(Path.Combine(_home, ".gitconfig"));
    }

    [Fact]
    public void Find_KnowsTheVariableOnlyWhenGitDoes()
    {
        _variables["HOME"] = _home;
        _variables["GIT_CONFIG_GLOBAL"] = Path.Combine(_home, "chosen");

        Find().ShouldBe(Path.Combine(_home, "chosen"));
        Find(new GitVersion(2, 31, 9)).ShouldBe(Path.Combine(_home, ".gitconfig"));

        _variables["GIT_CONFIG_GLOBAL"] = "chosen";
        Find().ShouldBeNull();
    }

    [Fact]
    public void Find_FindsTheHomeDirectoryOnWindowsAsGitDoes()
    {
        Find().ShouldBeNull();
        Find(isWindows: true).ShouldBeNull();

        _variables["USERPROFILE"] = _home;
        Find().ShouldBeNull();
        Find(isWindows: true).ShouldBe(Path.Combine(_home, ".gitconfig"));

        var share = Directory.CreateDirectory(Path.Combine(_home, "share")).FullName;
        var root = Path.GetPathRoot(share)!;
        _variables["HOMEDRIVE"] = root;
        _variables["HOMEPATH"] = share[root.Length..];
        Find(isWindows: true).ShouldBe(Path.Combine(share, ".gitconfig"));

        _variables["HOMEPATH"] = share[root.Length..] + "-gone";
        Find(isWindows: true).ShouldBe(Path.Combine(_home, ".gitconfig"));

        var system = Directory.CreateDirectory(Path.Combine(_home, "Windows", "system32")).FullName;
        _variables["SystemRoot"] = Path.Combine(_home, "Windows");
        _variables["HOMEPATH"] = system[root.Length..];
        Find(isWindows: true).ShouldBe(Path.Combine(_home, ".gitconfig"));

        _variables["HOME"] = share;
        Find(isWindows: true).ShouldBe(Path.Combine(share, ".gitconfig"));
    }

    private static void Write(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, string.Empty);
    }

    private string? Find(GitVersion? version = null, bool isWindows = false)
    {
        var environment = Substitute.For<ISystemEnvironment>();
        environment.IsWindows.Returns(isWindows);
        environment.GetVariable(Arg.Any<string>()).Returns(call => _variables.GetValueOrDefault(call.Arg<string>()));
        return UserConfigFile.Find(environment, version ?? New);
    }
}
