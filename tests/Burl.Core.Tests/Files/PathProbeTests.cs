using Burl.Core.Files;
using Shouldly;

namespace Burl.Core.Tests.Files;

public sealed class PathProbeTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("burl-probe-").FullName;
    private readonly PathProbe _probe = new(TimeProvider.System);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task LookAsync_TellsWhatIsThereNow()
    {
        var path = Path.Combine(_directory, "entry");
        (await LookAsync(path)).ShouldBe(PathKind.Missing);

        await File.WriteAllTextAsync(path, "x", TestContext.Current.CancellationToken);
        (await LookAsync(path)).ShouldBe(PathKind.File);

        File.Delete(path);
        Directory.CreateDirectory(path);
        (await LookAsync(path)).ShouldBe(PathKind.Directory);
    }

    [Fact]
    public async Task LookAsync_ADriveThatIsNotConnected_IsToldFromAMissingDirectory()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has drives apart from directories.");
        var used = Directory.GetLogicalDrives().Select(drive => drive[0]).ToHashSet();
        var free = "ZYXWVUTSRQPONMLKJIHGFED".First(letter => !used.Contains(letter));

        (await LookAsync($@"{free}:\work\repo")).ShouldBe(PathKind.DriveMissing);
    }

    private Task<PathKind> LookAsync(string path) => _probe.LookAsync(path, TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
}
