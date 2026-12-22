using Burl.Core.Processes;
using Burl.Testing;
using NSubstitute;

namespace Burl.Core.Tests.Processes;

public sealed class ExecutableLocatorTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("burl-locator-");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void FindOnPath_ReturnsTheFirstRunnableMatch()
    {
        var first = _root.CreateSubdirectory("first").FullName;
        var second = _root.CreateSubdirectory("second").FullName;
        var expected = TestProgram.Create(second, "code");
        File.WriteAllText(Path.Combine(first, "code"), "not runnable");

        Locator(first, second).FindOnPath("code").ShouldBe(expected);
    }

    [Fact]
    public void FindOnPath_SkipsRelativeEntries()
    {
        var relative = $"burl-relative-{Guid.NewGuid():N}";
        var directory = Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory, relative));
        try
        {
            TestProgram.Create(directory.FullName, "code");

            Locator(relative).FindOnPath("code").ShouldBeNull();
            Locator(".").FindOnPath("code").ShouldBeNull();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void OnWindows_OnlyExeAndComFilesAreRunnable()
    {
        File.WriteAllText(Path.Combine(_root.FullName, "code.cmd"), "@echo off");
        File.WriteAllText(Path.Combine(_root.FullName, "subl.exe"), "MZ");
        var locator = new ExecutableLocator(SystemEnvironment(isWindows: true, ("PATH", _root.FullName)));

        locator.FindOnPath("code").ShouldBeNull();
        locator.FindOnPath("subl").ShouldBe(Path.Combine(_root.FullName, "subl.exe"));
        locator.IsRunnable(Path.Combine(_root.FullName, "code.cmd")).ShouldBeFalse();
    }

    [Fact]
    public void FindFirst_ExpandsVariablesAndSkipsLocationsWithAMissingVariable()
    {
        var expected = TestProgram.Create(_root.CreateSubdirectory("Programs").FullName, "editor");
        var locator = new ExecutableLocator(SystemEnvironment(OperatingSystem.IsWindows(), ("APPS", _root.FullName)));

        locator.FindFirst([Path.Combine("%MISSING%", "editor"), Path.Combine("%APPS%", "Programs", Path.GetFileName(expected))]).ShouldBe(expected);
    }

    [Fact]
    public void Locate_TakesAFullPathOrANameOnPathButNeverARelativePath()
    {
        var program = TestProgram.Create(_root.FullName, "tool");
        var locator = Locator(_root.FullName);

        locator.Locate("tool").ShouldBe(program);
        locator.Locate(program).ShouldBe(program);
        locator.Locate("./tool").ShouldBeNull();
        locator.Locate("bin/tool").ShouldBeNull();
        locator.Locate("missing").ShouldBeNull();
    }

    private static ExecutableLocator Locator(params string[] path) =>
        new(SystemEnvironment(OperatingSystem.IsWindows(), ("PATH", string.Join(Path.PathSeparator, path))));

    private static ISystemEnvironment SystemEnvironment(bool isWindows, params (string Name, string Value)[] variables)
    {
        var environment = Substitute.For<ISystemEnvironment>();
        environment.IsWindows.Returns(isWindows);
        environment.GetVariable(Arg.Any<string>()).Returns((string?)null);
        foreach (var (name, value) in variables)
        {
            environment.GetVariable(name).Returns(value);
        }

        return environment;
    }
}
