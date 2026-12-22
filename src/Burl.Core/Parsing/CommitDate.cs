using System.Globalization;

namespace Burl.Core.Parsing;

/// <summary>
/// Reads the dates of commits and tags in git's raw form, <c>&lt;seconds&gt; &lt;±hhmm&gt;</c>. git stores whatever the
/// program that wrote the commit put there, so no value is an error: a date after the year 9999 becomes the last one
/// <see cref="DateTimeOffset"/> can hold, an impossible time zone becomes UTC, and a missing or unreadable date is
/// 1970-01-01, as git shows it.
/// </summary>
internal static class CommitDate
{
    private static readonly TimeSpan MaxOffset = TimeSpan.FromHours(14);

    private static readonly long MinSeconds = (DateTimeOffset.MinValue + MaxOffset).ToUnixTimeSeconds();

    private static readonly long MaxSeconds = (DateTimeOffset.MaxValue - MaxOffset).ToUnixTimeSeconds();

    public static DateTimeOffset Parse(string raw)
    {
        var space = raw.IndexOf(' ', StringComparison.Ordinal);
        return space < 0 ? Parse(raw, string.Empty) : Parse(raw.AsSpan(0, space), raw.AsSpan(space + 1));
    }

    public static DateTimeOffset Parse(ReadOnlySpan<char> seconds, ReadOnlySpan<char> zone)
    {
        var time = long.TryParse(seconds, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)
            ? DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(value, MinSeconds, MaxSeconds))
            : DateTimeOffset.UnixEpoch;
        return time.ToOffset(ParseOffset(zone));
    }

    private static TimeSpan ParseOffset(ReadOnlySpan<char> zone)
    {
        if (!int.TryParse(zone, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
        {
            return TimeSpan.Zero;
        }

        var (hours, minutes) = Math.DivRem(value, 100);
        var offset = new TimeSpan(hours, minutes, 0);
        return Math.Abs(minutes) < 60 && offset >= -MaxOffset && offset <= MaxOffset ? offset : TimeSpan.Zero;
    }
}
