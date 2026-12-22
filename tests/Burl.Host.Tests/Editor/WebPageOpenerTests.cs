using Burl.Core.Processes;
using Burl.Host.Editor;
using Burl.Testing;

namespace Burl.Host.Tests.Editor;

public sealed class WebPageOpenerTests : IDisposable
{
    private readonly EditorTestFiles _files = new();
    private readonly RecordingStarter _starter = new();

    public void Dispose() => _files.Dispose();

    [Fact]
    public void Open_OnWindows_OpensThePageThroughTheShell()
    {
        var page = new Uri("https://github.com/example-org/app/commit/0123abc");

        Opener(new FakeSystemEnvironment(isWindows: true)).Open(page);

        var started = _starter.Started.ShouldHaveSingleItem();
        started.FileName.ShouldBe(page.AbsoluteUri);
        started.UseShellExecute.ShouldBeTrue();
    }

    [Fact]
    public void Open_UsesTheBrowserOfTheRunningSystemWithThePageAsOneArgument()
    {
        var bin = _files.CreateDirectory("bin");
        var xdgOpen = TestProgram.Create(bin, "xdg-open");
        var page = new Uri("https://github.com/example-org/app/blob/0123abc/a%20b.txt#L4");

        Opener(EditorTestFiles.PathEnvironment(bin)).Open(page);

        var started = _starter.Started.ShouldHaveSingleItem();
        if (OperatingSystem.IsWindows())
        {
            started.FileName.ShouldBe(page.AbsoluteUri);
            started.UseShellExecute.ShouldBeTrue();
        }
        else
        {
            started.FileName.ShouldBe(xdgOpen);
            started.UseShellExecute.ShouldBeFalse();
            started.ArgumentList.ShouldBe([page.AbsoluteUri]);
        }
    }

    [Theory]
    [InlineData("http://github.com/example-org/app")]
    [InlineData("https://github.com.example/example-org/app")]
    [InlineData("https://gitlab.example/example-org/app")]
    [InlineData("https://user@github.com/example-org/app")]
    [InlineData("https://github.com:8443/example-org/app")]
    [InlineData("file:///etc/passwd")]
    [InlineData("javascript:alert(1)")]
    public void Open_RefusesOtherPages(string url)
    {
        Should.Throw<ArgumentException>(() => Opener(new FakeSystemEnvironment(isWindows: true)).Open(new Uri(url)));

        _starter.Started.ShouldBeEmpty();
    }

    private WebPageOpener Opener(ISystemEnvironment environment) => new(environment, new ExecutableLocator(environment), _starter);
}
