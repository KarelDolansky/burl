using Burl.Host.Editor;

namespace Burl.Host.Tests.Editor;

public sealed class ExecutableLocatorTests : IDisposable
{
    private readonly EditorTestFiles _files = new();

    public void Dispose() => _files.Dispose();

    [Fact]
    public void FindOnPath_ReturnsTheFirstRunnableMatch()
    {
        var first = _files.CreateDirectory("first");
        var second = _files.CreateDirectory("second");
        var expected = EditorTestFiles.CreateProgram(second, "code");
        File.WriteAllText(Path.Combine(first, "code"), "not runnable");

        new ExecutableLocator(EditorTestFiles.PathEnvironment(first, second)).FindOnPath("code").ShouldBe(expected);
    }

    [Fact]
    public void FindOnPath_SkipsRelativeEntries()
    {
        var relative = $"burl-relative-{Guid.NewGuid():N}";
        var directory = Directory.CreateDirectory(Path.Combine(Environment.CurrentDirectory, relative));
        try
        {
            EditorTestFiles.CreateProgram(directory.FullName, "code");

            new ExecutableLocator(EditorTestFiles.PathEnvironment(relative)).FindOnPath("code").ShouldBeNull();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void OnWindows_OnlyExeAndComFilesAreRunnable()
    {
        var directory = _files.CreateDirectory("bin");
        File.WriteAllText(Path.Combine(directory, "code.cmd"), "@echo off");
        File.WriteAllText(Path.Combine(directory, "subl.exe"), "MZ");
        var locator = new ExecutableLocator(new FakeSystemEnvironment(isWindows: true, new() { ["PATH"] = directory }));

        locator.FindOnPath("code").ShouldBeNull();
        locator.FindOnPath("subl").ShouldBe(Path.Combine(directory, "subl.exe"));
        locator.IsRunnable(Path.Combine(directory, "code.cmd")).ShouldBeFalse();
    }

    [Fact]
    public void FindFirst_ExpandsVariablesAndSkipsLocationsWithAMissingVariable()
    {
        var directory = _files.CreateDirectory("Programs");
        var expected = EditorTestFiles.CreateProgram(directory, "editor");
        var environment = EditorTestFiles.PathEnvironment();
        environment.Variables["APPS"] = _files.Root;
        var locator = new ExecutableLocator(environment);

        locator.FindFirst([Path.Combine("%MISSING%", "editor"), Path.Combine("%APPS%", "Programs", Path.GetFileName(expected))]).ShouldBe(expected);
    }
}
