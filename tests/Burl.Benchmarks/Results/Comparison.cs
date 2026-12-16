namespace Burl.Benchmarks.Results;

/// <summary>A measurement of this run next to the same measurement of the previous run.</summary>
public sealed record Change(string Name, double Baseline, double Current, bool IsRegression)
{
    public double Ratio => Baseline == 0 ? double.PositiveInfinity : Current / Baseline;
}

/// <summary>
/// Compares a run with the previous one. A measurement regresses when it is slower by more than the relative
/// threshold and by more than an absolute floor: below the floor, runner noise is larger than any real change.
/// </summary>
public static class Comparison
{
    public static IReadOnlyList<Change> Compare(ResultFile baseline, ResultFile current, double threshold, double floorMilliseconds)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(current);
        var previous = baseline.Measurements.ToDictionary(m => m.Name, StringComparer.Ordinal);
        return current.Measurements
            .Where(m => previous.ContainsKey(m.Name))
            .Select(m =>
            {
                var before = previous[m.Name].Milliseconds;
                var regression = m.Milliseconds > before * (1 + threshold) && m.Milliseconds - before > floorMilliseconds;
                return new Change(m.Name, before, m.Milliseconds, regression);
            })
            .ToList();
    }
}
