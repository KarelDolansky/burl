using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace Burl.Core.Watching;

public sealed class WatcherOptions
{
    public const string SectionName = "Burl:Watcher";

    /// <summary>Quiet time after the last file-system event before the views are notified.</summary>
    [Range(typeof(TimeSpan), "00:00:00.010", "00:00:10")]
    public TimeSpan Debounce { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>Longest wait from the first event of a burst, so a steady stream of events still notifies.</summary>
    [Range(typeof(TimeSpan), "00:00:00.010", "00:01:00")]
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Changed working-tree paths checked against the ignore rules per notification; more count as a status change.</summary>
    [Range(1, 1_000_000)]
    public int MaxCheckedPaths { get; set; } = 10_000;

    /// <summary>
    /// Pause between two polls of a repository on a server, which has no file-system events; longer when the poll itself
    /// took longer.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00.010", "00:05:00")]
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>How long a repository that was just opened is watched without a subscriber.</summary>
    [Range(typeof(TimeSpan), "00:00:00", "00:01:00")]
    public TimeSpan WarmUp { get; set; } = TimeSpan.FromSeconds(10);
}

[OptionsValidator]
public sealed partial class WatcherOptionsValidator : IValidateOptions<WatcherOptions>;
