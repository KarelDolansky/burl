using System.Drawing;
using Burl.Host.Features.AppState;

namespace Burl.Host.Tests.Features.AppState;

public sealed class WindowPlacementTrackerTests
{
    private static readonly Rectangle Normal = new(100, 80, 1400, 900);
    private static readonly Rectangle Screen = new(0, 0, 1920, 1040);
    private static readonly Rectangle SecondScreen = new(1920, 0, 2560, 1400);
    private static readonly Rectangle[] Monitors = [Screen, SecondScreen];

    [Fact]
    public void Knows_nothing_before_the_first_update()
    {
        new WindowPlacementTracker().Placement.ShouldBeNull();
    }

    [Fact]
    public void Follows_moves_and_resizes()
    {
        var tracker = new WindowPlacementTracker();
        tracker.Update(Normal, maximized: false, minimized: false, Monitors);
        tracker.Update(Normal with { X = 300, Width = 1200 }, maximized: false, minimized: false, Monitors);

        tracker.Placement.ShouldBe(new WindowPlacement(300, 80, 1200, 900, Maximized: false));
    }

    [Fact]
    public void Keeps_the_normal_bounds_while_maximised()
    {
        var tracker = new WindowPlacementTracker();
        tracker.Update(Normal, maximized: false, minimized: false, Monitors);
        tracker.Update(Screen, maximized: true, minimized: false, Monitors);

        tracker.Placement.ShouldBe(new WindowPlacement(100, 80, 1400, 900, Maximized: true));
    }

    [Fact]
    public void Ignores_a_minimised_window()
    {
        var tracker = new WindowPlacementTracker();
        tracker.Update(Normal, maximized: true, minimized: false, Monitors);
        tracker.Update(new Rectangle(-32000, -32000, 160, 28), maximized: false, minimized: true, Monitors);

        tracker.Placement.ShouldBeNull();
        tracker.Update(Normal, maximized: false, minimized: false, Monitors);
        tracker.Placement.ShouldBe(new WindowPlacement(100, 80, 1400, 900, Maximized: false));
    }

    [Fact]
    public void Starts_from_the_restored_placement()
    {
        var tracker = new WindowPlacementTracker();
        var restored = new WindowPlacement(100, 80, 1400, 900, Maximized: true);
        tracker.Start(restored);
        tracker.Update(Screen, maximized: true, minimized: false, Monitors);

        tracker.Placement.ShouldBe(restored);
    }

    [Fact]
    public void Follows_a_maximised_window_to_another_monitor_and_back()
    {
        var tracker = new WindowPlacementTracker();
        tracker.Update(Normal, maximized: false, minimized: false, Monitors);
        tracker.Update(Screen, maximized: true, minimized: false, Monitors);
        tracker.Update(SecondScreen, maximized: true, minimized: false, Monitors);

        tracker.Placement.ShouldBe(new WindowPlacement(2020, 80, 1400, 900, Maximized: true));

        tracker.Update(Screen, maximized: true, minimized: false, Monitors);
        tracker.Placement.ShouldBe(new WindowPlacement(100, 80, 1400, 900, Maximized: true));
    }

    [Fact]
    public void A_maximised_window_that_visits_a_smaller_monitor_keeps_its_normal_size()
    {
        var large = new Rectangle(2000, 100, 2300, 1200);
        var tracker = new WindowPlacementTracker();
        tracker.Update(large, maximized: false, minimized: false, Monitors);
        tracker.Update(SecondScreen, maximized: true, minimized: false, Monitors);
        tracker.Update(Screen, maximized: true, minimized: false, Monitors);

        tracker.Placement.ShouldBe(new WindowPlacement(0, 0, 1920, 1040, Maximized: true));

        tracker.Update(SecondScreen, maximized: true, minimized: false, Monitors);
        tracker.Placement.ShouldBe(new WindowPlacement(2000, 100, 2300, 1200, Maximized: true));
    }

    [Fact]
    public void A_maximised_window_without_a_known_position_keeps_its_normal_bounds()
    {
        var tracker = new WindowPlacementTracker();
        tracker.Update(Normal, maximized: false, minimized: false, []);
        tracker.Update(SecondScreen, maximized: true, minimized: false, []);

        tracker.Placement.ShouldBe(new WindowPlacement(100, 80, 1400, 900, Maximized: true));
    }
}
