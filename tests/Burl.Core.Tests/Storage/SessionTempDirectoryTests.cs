using Burl.Core.Storage;

namespace Burl.Core.Tests.Storage;

public sealed class SessionTempDirectoryTests
{
    [Fact]
    public void ScratchesAreSeparateAndTheSessionDirectoryIsDeletedOnDispose()
    {
        var temp = new SessionTempDirectory();
        var first = temp.CreateScratch();
        using var second = temp.CreateScratch();
        var root = Path.GetDirectoryName(first.Path)!;

        first.Path.ShouldNotBe(second.Path);
        Path.GetDirectoryName(second.Path).ShouldBe(root);
        first.Dispose();
        Directory.Exists(first.Path).ShouldBeFalse();
        Directory.Exists(second.Path).ShouldBeTrue();

        temp.Dispose();
        Directory.Exists(root).ShouldBeFalse();
        Should.Throw<ObjectDisposedException>(temp.CreateScratch);
    }

    [Fact]
    public void TheSessionDirectoryIsPrivateToTheUser()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new SessionTempDirectory();
        using var scratch = temp.CreateScratch();

        File.GetUnixFileMode(Path.GetDirectoryName(scratch.Path)!)
            .ShouldBe(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
