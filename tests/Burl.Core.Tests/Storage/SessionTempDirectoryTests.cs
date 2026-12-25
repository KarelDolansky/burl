using Burl.Core.Storage;
using Burl.Core.Tests.Infrastructure;

namespace Burl.Core.Tests.Storage;

public sealed class SessionTempDirectoryTests
{
    [Fact]
    public void ScratchesAreSeparateAndDeletedAtTheLatestWithTheSession()
    {
        var temp = new SessionTempDirectory();
        var first = temp.CreateScratch();
        var second = temp.CreateScratch();
        File.WriteAllText(Path.Combine(second.Path, "a.txt"), "a");

        first.Path.ShouldNotBe(second.Path);
        first.Dispose();
        Directory.Exists(first.Path).ShouldBeFalse();
        Directory.Exists(second.Path).ShouldBeTrue();

        temp.Dispose();
        Directory.Exists(second.Path).ShouldBeFalse();
        Should.NotThrow(second.Dispose);
        Should.Throw<ObjectDisposedException>(temp.CreateScratch);
    }

    [Fact]
    public void AScratchThatIsGoneAlreadyDoesNotFail()
    {
        using var temp = new SessionTempDirectory();
        var scratch = temp.CreateScratch();
        Directory.Delete(scratch.Path);

        Should.NotThrow(scratch.Dispose);
    }

    [Fact]
    public void AScratchThatCannotBeDeletedGoesWithTheSession()
    {
        using var temp = new SessionTempDirectory();
        var scratch = temp.CreateScratch();
        var file = Path.Combine(scratch.Path, "a.txt");
        File.WriteAllText(file, "a");
        using (HeldFile.Hold(file))
        {
            Should.NotThrow(scratch.Dispose);
            Directory.Exists(scratch.Path).ShouldBeTrue();
        }

        temp.Dispose();

        Directory.Exists(scratch.Path).ShouldBeFalse();
    }

    [Fact]
    public void AScratchIsPrivateToTheUser()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var temp = new SessionTempDirectory();
        using var scratch = temp.CreateScratch();

        File.GetUnixFileMode(scratch.Path).ShouldBe(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
