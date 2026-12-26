using Burl.Core.Storage;
using Burl.Testing;
using Shouldly;

namespace Burl.Core.Tests.Storage;

public sealed class FreeSpaceTests
{
    [Fact]
    public void Below_TellsWhatIsFreeOnTheDiskOfADirectory()
    {
        using var repository = TestRepository.Create();

        var free = new FreeSpace().Below(repository.Path).ShouldNotBeNull();

        free.ShouldBeGreaterThan(0);
        free.ShouldBeLessThanOrEqualTo(new DriveInfo(Path.GetPathRoot(repository.Path)!).TotalSize + new DriveInfo(repository.Path).TotalSize);
    }

    [Fact]
    public void Below_DoesNotKnowADirectoryThatIsNotThere() =>
        new FreeSpace().Below(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName())).ShouldBeNull();
}
