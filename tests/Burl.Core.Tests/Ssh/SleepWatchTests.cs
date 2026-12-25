using Burl.Core.Ssh;
using Microsoft.Extensions.Time.Testing;

namespace Burl.Core.Tests.Ssh;

/// <summary><see cref="FakeTimeProvider.AdjustTime"/> moves the time of day without a tick, as sleep does.</summary>
public sealed class SleepWatchTests : IDisposable
{
    private readonly FakeTimeProvider _time = new();
    private readonly SleepWatch _watch;
    private int _wakes;

    public SleepWatchTests()
    {
        _watch = new SleepWatch(TimeSpan.FromSeconds(15), () => _wakes++, _time);
        _watch.Check();
    }

    public void Dispose() => _watch.Dispose();

    [Fact]
    public void Check_ReportsASleepOnce()
    {
        Sleep(TimeSpan.FromMinutes(1));

        _watch.Check();
        _watch.Check();

        _wakes.ShouldBe(1);
    }

    [Fact]
    public void Timer_ReportsASleepThatNobodyAskedAbout()
    {
        Sleep(TimeSpan.FromMinutes(1));

        _time.Advance(TimeSpan.FromSeconds(2));

        _wakes.ShouldBe(1);
    }

    [Fact]
    public void Check_KnowsATimeWithoutCommandsFromASleep()
    {
        for (var tick = 0; tick < 60; tick++)
        {
            _time.Advance(TimeSpan.FromSeconds(2));
        }

        _watch.Check();

        _wakes.ShouldBe(0);
    }

    [Fact]
    public void Check_ReportsASleepAfterTheClockWasSetBack()
    {
        Sleep(TimeSpan.FromHours(-1));
        _watch.Check();
        _wakes.ShouldBe(0);

        Sleep(TimeSpan.FromMinutes(1));
        _watch.Check();
        _wakes.ShouldBe(1);
    }

    [Fact]
    public void Dispose_StopsWatching()
    {
        _watch.Dispose();
        Sleep(TimeSpan.FromMinutes(1));

        _time.Advance(TimeSpan.FromSeconds(2));
        _watch.Check();

        _wakes.ShouldBe(0);
    }

    private void Sleep(TimeSpan time) => _time.AdjustTime(_time.GetUtcNow() + time);
}
