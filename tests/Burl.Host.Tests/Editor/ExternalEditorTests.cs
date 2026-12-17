using System.ComponentModel;
using System.Diagnostics;
using Burl.Host.Editor;

namespace Burl.Host.Tests.Editor;

public sealed class ExternalEditorTests : IDisposable
{
    private readonly EditorTestFiles _files = new();
    private readonly RecordingStarter _starter = new();

    public void Dispose() => _files.Dispose();

    [Fact]
    public void Open_StartsTheEditorWithTheFileAndLineAsSeparateArguments()
    {
        var bin = _files.CreateDirectory("bin");
        var code = EditorTestFiles.CreateProgram(bin, "code");
        var file = _files.CreateFile(Path.Combine("work", "a b;$(x).txt"));

        Editor(EditorTestFiles.PathEnvironment(bin)).Open(EditorSettings.Default, _files.Root, file, line: 7);

        var started = _starter.Started.ShouldHaveSingleItem();
        started.FileName.ShouldBe(code);
        started.UseShellExecute.ShouldBeFalse();
        started.ArgumentList.ShouldBe(["--goto", $"{file}:7"]);
        started.WorkingDirectory.ShouldBe(_files.Root);
    }

    [Fact]
    public void Open_RunsATerminalEditorInTheTerminal()
    {
        var bin = _files.CreateDirectory("bin");
        var vim = EditorTestFiles.CreateProgram(bin, "vim");
        var kitty = EditorTestFiles.CreateProgram(bin, "kitty");
        var file = _files.CreateFile("a.txt");

        Editor(EditorTestFiles.PathEnvironment(bin)).Open(new EditorSettings(Preset: "vim", TerminalCommand: "kitty -e {command}"), _files.Root, file, line: 3);

        var started = _starter.Started.ShouldHaveSingleItem();
        started.FileName.ShouldBe(kitty);
        started.ArgumentList.ShouldBe(["-e", vim, "+3", file]);
    }

    [Fact]
    public void Open_OnWindowsGivesATerminalEditorItsOwnConsoleWindow()
    {
        var bin = _files.CreateDirectory("bin");
        var vim = Path.Combine(bin, "vim.exe");
        File.WriteAllText(vim, "MZ");
        var file = _files.CreateFile("a.txt");
        var environment = new FakeSystemEnvironment(isWindows: true, new() { ["PATH"] = bin });

        Editor(environment).Open(new EditorSettings(Preset: "vim"), _files.Root, file, line: 2);

        var started = _starter.Started.ShouldHaveSingleItem();
        started.FileName.ShouldBe(vim);
        started.UseShellExecute.ShouldBeTrue();
        started.ArgumentList.ShouldBe(["+2", file]);
    }

    [Theory]
    [InlineData("tool.exe")]
    [InlineData("run.BAT")]
    [InlineData("shortcut.lnk")]
    [InlineData("custom.xyz")]
    public void Open_OnWindowsTheSystemDefaultNeverRunsAProgram(string name)
    {
        var file = _files.CreateFile(name);
        var environment = new FakeSystemEnvironment(isWindows: true, new() { ["PATHEXT"] = ".COM;.EXE;.XYZ" });

        var exception = Should.Throw<EditorLaunchException>(() => Editor(environment).Open(EditorSettings.Default, _files.Root, file, 1));

        exception.Kind.ShouldBe(EditorFailureKind.Refused);
        _starter.Started.ShouldBeEmpty();
    }

    [Fact]
    public void Open_OnWindowsTheSystemDefaultOpensADocument()
    {
        var file = _files.CreateFile("notes.txt");

        Editor(new FakeSystemEnvironment(isWindows: true)).Open(EditorSettings.Default, _files.Root, file, 1);

        var started = _starter.Started.ShouldHaveSingleItem();
        started.FileName.ShouldBe(file);
        started.UseShellExecute.ShouldBeTrue();
    }

    [Fact]
    public void Open_OnLinuxTheSystemDefaultNeverRunsAnExecutableOrDesktopFile()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var bin = _files.CreateDirectory("bin");
        EditorTestFiles.CreateProgram(bin, "xdg-open");
        var script = _files.CreateFile("build.sh", "#!/bin/sh\n");
        EditorTestFiles.MakeExecutable(script);
        var desktop = _files.CreateFile("app.desktop", "[Desktop Entry]\n");
        var link = Path.Combine(_files.Root, "readme.txt");
        File.CreateSymbolicLink(link, script);
        var environment = new FakeSystemEnvironment(isWindows: false, new() { ["PATH"] = bin });

        foreach (var file in (string[])[script, desktop, link])
        {
            Should.Throw<EditorLaunchException>(() => Editor(environment).Open(EditorSettings.Default, _files.Root, file, 1))
                .Kind.ShouldBe(EditorFailureKind.Refused);
        }

        _starter.Started.ShouldBeEmpty();
    }

    [Fact]
    public void Open_ReportsAnEditorThatCannotBeStarted()
    {
        var bin = _files.CreateDirectory("bin");
        EditorTestFiles.CreateProgram(bin, "code");
        _starter.Failure = new Win32Exception(2, "No such file or directory");

        var exception = Should.Throw<EditorLaunchException>(
            () => Editor(EditorTestFiles.PathEnvironment(bin)).Open(EditorSettings.Default, _files.Root, _files.CreateFile("a.txt"), 1));

        exception.Kind.ShouldBe(EditorFailureKind.Unavailable);
        exception.Message.ShouldBe("Visual Studio Code could not be started: No such file or directory");
    }

    private ExternalEditor Editor(ISystemEnvironment environment) =>
        new(new EditorResolver(environment, new ExecutableLocator(environment)), environment, _starter);
}
