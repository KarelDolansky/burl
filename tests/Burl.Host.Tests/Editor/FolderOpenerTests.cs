using System.ComponentModel;
using Burl.Core.Processes;
using Burl.Host.Editor;
using Burl.Testing;

namespace Burl.Host.Tests.Editor;

public sealed class FolderOpenerTests : IDisposable
{
    private readonly EditorTestFiles _files = new();
    private readonly RecordingStarter _starter = new();

    public void Dispose() => _files.Dispose();

    [Fact]
    public void Open_OnWindows_OpensTheFolderThroughTheShell()
    {
        var folder = _files.CreateDirectory("a b;$(x)");

        Opener(new FakeSystemEnvironment(isWindows: true)).Open(folder);

        var started = _starter.Started.ShouldHaveSingleItem();
        started.FileName.ShouldBe(folder);
        started.UseShellExecute.ShouldBeTrue();
        started.ArgumentList.ShouldBeEmpty();
    }

    [Fact]
    public void Open_UsesTheFileManagerOfTheRunningSystem()
    {
        var bin = _files.CreateDirectory("bin");
        var xdgOpen = TestProgram.Create(bin, "xdg-open");
        var folder = _files.CreateDirectory("a b;$(x)");

        Opener(EditorTestFiles.PathEnvironment(bin)).Open(folder);

        var started = _starter.Started.ShouldHaveSingleItem();
        if (OperatingSystem.IsWindows())
        {
            started.FileName.ShouldBe(folder);
            started.UseShellExecute.ShouldBeTrue();
        }
        else
        {
            started.FileName.ShouldBe(xdgOpen);
            started.UseShellExecute.ShouldBeFalse();
            started.ArgumentList.ShouldBe([folder]);
        }
    }

    [Fact]
    public void Open_OnLinuxWithoutXdgOpen_Fails()
    {
        var environment = new FakeSystemEnvironment(isWindows: false, new Dictionary<string, string?> { ["PATH"] = _files.CreateDirectory("bin") });

        var failure = Should.Throw<EditorLaunchException>(() => Opener(environment).Open(_files.Root));

        failure.Kind.ShouldBe(EditorFailureKind.Unavailable);
        failure.Message.ShouldContain("xdg-open");
        _starter.Started.ShouldBeEmpty();
    }

    [Fact]
    public void Open_WhenTheProcessCannotStart_Fails()
    {
        _starter.Failure = new Win32Exception(2, "The system cannot find the file specified.");

        var failure = Should.Throw<EditorLaunchException>(() => Opener(new FakeSystemEnvironment(isWindows: true)).Open(_files.Root));

        failure.Kind.ShouldBe(EditorFailureKind.Unavailable);
        failure.InnerException.ShouldBeOfType<Win32Exception>();
    }

    private FolderOpener Opener(ISystemEnvironment environment) => new(environment, new ExecutableLocator(environment), _starter);
}
