using Burl.Core.Git;

namespace Burl.Core.Tests.Git;

public sealed class PathBatchesTests
{
    [Fact]
    public void Split_KeepsTheOrderAndTheLimit()
    {
        var paths = Enumerable.Range(0, 1000).Select(number => $"some/directory/file-{number:D4}.txt").ToList();

        var batches = PathBatches.Split(paths).ToList();

        batches.Count.ShouldBeGreaterThan(1);
        batches.SelectMany(batch => batch).ShouldBe(paths);
        batches.ShouldAllBe(batch => batch.Count > 0 && batch.Sum(path => path.Length + 3) < 32_000);
    }

    [Fact]
    public void Split_APathOverTheLimitIsABatchOfItsOwn()
    {
        var longPath = new string('a', 40_000);

        PathBatches.Split(["a", longPath, "b"]).ShouldBe([["a"], [longPath], ["b"]]);
    }

    [Fact]
    public void Split_NoPathsAreNoBatch() => PathBatches.Split([]).ShouldBeEmpty();
}
