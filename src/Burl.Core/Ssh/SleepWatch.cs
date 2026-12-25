namespace Burl.Core.Ssh;

/// <summary>
/// Notices that the computer slept: the time of day has moved on by more than <paramref name="longest"/> since a timer
/// last ticked. The timers and clocks of the operating systems differ in whether they go on during sleep, so nothing
/// else tells. A process that did not run for so long, or a clock that was set, counts as sleep too.
/// </summary>
/// <param name="longest">The longest time between two ticks of a computer that is awake.</param>
/// <param name="woke">Called once after every sleep, by the first tick or <see cref="Check"/>.</param>
/// <param name="timeProvider">The time of day and the timer.</param>
internal sealed class SleepWatch(TimeSpan longest, Action woke, TimeProvider timeProvider) : IDisposable
{
    /// <summary>How soon after a sleep a connection that waits is left, when no command asks earlier.</summary>
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(2);

    private readonly Lock _lock = new();
    private ITimer? _timer;
    private DateTimeOffset _awakeAt;
    private bool _disposed;

    /// <summary>Looks at the time now instead of waiting for the next tick; the first call starts the timer.</summary>
    public void Check()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            var now = timeProvider.GetUtcNow();
            var slept = _timer is not null && now - _awakeAt > longest;
            _awakeAt = now;
            _timer ??= timeProvider.CreateTimer(static watch => ((SleepWatch)watch!).Check(), this, Tick, Tick);
            if (slept)
            {
                woke();
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _timer?.Dispose();
        }
    }
}
