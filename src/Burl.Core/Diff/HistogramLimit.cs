using Burl.Core.Git;

namespace Burl.Core.Diff;

/// <summary>
/// Keeps comparisons with <c>histogram</c> from taking many seconds. After every change it finds, it looks through the
/// rest of the file again, so its time grows with the number of changes times the length of the file: 20,000 changes in
/// 140,000 lines take 8 s. <c>patience</c>, from which it is derived, needs 0.04 s for them. What decides is the number of
/// changes, so showing a diff and staging lines of it get the same ones; staging refuses changes that differ from the shown.
/// </summary>
internal static class HistogramLimit
{
    private const string Histogram = "histogram";
    private const string Patience = "patience";

    /// <summary>Most comparisons end sooner, so they cost no second git process.</summary>
    private static readonly TimeSpan UsualTime = TimeSpan.FromMilliseconds(250);

    /// <summary>Changes times lines that histogram works through in almost a second.</summary>
    private const long MaxWork = 150_000_000;

    /// <param name="algorithm">The algorithm to compare with.</param>
    /// <param name="compare">Runs <c>git diff -U0</c> of one file with an algorithm.</param>
    /// <param name="cancellationToken">Cancels git.</param>
    public static async Task<GitResult> RunAsync(string algorithm, Func<string, CancellationToken, Task<GitResult>> compare, CancellationToken cancellationToken)
    {
        if (algorithm != Histogram)
        {
            return await compare(algorithm, cancellationToken);
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var histogram = compare(Histogram, stop.Token);
        try
        {
            if (await Task.WhenAny(histogram, Task.Delay(UsualTime, stop.Token)) == histogram)
            {
                return await histogram;
            }

            var patience = await compare(Patience, cancellationToken);
            return Work(patience) > MaxWork ? patience : await histogram;
        }
        finally
        {
            await stop.CancelAsync();
            await ((Task)histogram).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private static long Work(GitResult result)
    {
        var hunks = HunkParser.Parse(result.StandardOutput.Span).Hunks;
        return hunks.Count == 0 ? 0 : (long)hunks.Count * Math.Max(hunks[^1].OldStart, hunks[^1].NewStart);
    }
}
