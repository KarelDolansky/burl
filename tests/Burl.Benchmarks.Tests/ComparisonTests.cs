using Burl.Benchmarks.Results;

namespace Burl.Benchmarks.Tests;

public sealed class ComparisonTests
{
    [Fact]
    public void SlowdownOverThresholdAndFloorIsARegression()
    {
        var baseline = new ResultFile([new("open-to-status", 100), new("file-read", 0.1), new("diff-switch", 10), new("gone", 5)]);
        var current = new ResultFile([new("open-to-status", 125), new("file-read", 0.2), new("diff-switch", 11.5), new("new", 1)]);

        var changes = Comparison.Compare(baseline, current, threshold: 0.2, floorMilliseconds: 1);

        changes.Select(c => c.Name).ShouldBe(["open-to-status", "file-read", "diff-switch"]);
        changes.Single(c => c.Name == "open-to-status").IsRegression.ShouldBeTrue();
        changes.Single(c => c.Name == "file-read").IsRegression.ShouldBeFalse();
        changes.Single(c => c.Name == "diff-switch").IsRegression.ShouldBeFalse();
    }

    [Fact]
    public void ResultFilesRoundTripAndMerge()
    {
        var path = Path.Combine(Path.GetTempPath(), $"burl-results-{Guid.NewGuid():N}.json");
        try
        {
            var targets = new ResultFile([new("open-to-status", 55.5, 2000)]);
            var micro = new ResultFile([new("micro/StatusParser", 0.25)]);

            ResultFile.Merge(targets, micro).Write(path);
            var read = ResultFile.Read(path);

            read.Measurements.ShouldBe([new Measurement("open-to-status", 55.5, 2000), new Measurement("micro/StatusParser", 0.25)]);
            read.Measurements[0].MissesTarget.ShouldBeFalse();
            new Measurement("x", 3, 2).MissesTarget.ShouldBeTrue();
        }
        finally
        {
            File.Delete(path);
        }
    }
}
