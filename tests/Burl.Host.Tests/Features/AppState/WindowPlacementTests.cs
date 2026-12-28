using System.Drawing;
using Burl.Host.Features.AppState;

namespace Burl.Host.Tests.Features.AppState;

public sealed class WindowPlacementTests
{
    private static readonly Rectangle Primary = new(0, 0, 1920, 1040);
    private static readonly Rectangle RightOfPrimary = new(1920, 0, 2560, 1400);

    [Fact]
    public void A_window_on_a_monitor_keeps_its_place()
    {
        var saved = new WindowPlacement(100, 80, 1400, 900, Maximized: false);

        saved.FitTo([Primary]).ShouldBe(saved);
    }

    [Fact]
    public void A_window_on_the_second_monitor_stays_there()
    {
        var saved = new WindowPlacement(2200, 100, 1600, 1000, Maximized: true);

        saved.FitTo([Primary, RightOfPrimary]).ShouldBe(saved);
    }

    [Fact]
    public void A_window_on_a_disconnected_monitor_is_not_restored()
    {
        var saved = new WindowPlacement(2200, 100, 1600, 1000, Maximized: false);

        saved.FitTo([Primary]).ShouldBeNull();
    }

    [Fact]
    public void A_window_whose_title_bar_is_above_the_screen_is_not_restored()
    {
        var saved = new WindowPlacement(100, -500, 1400, 900, Maximized: false);

        saved.FitTo([Primary]).ShouldBeNull();
    }

    [Fact]
    public void A_window_with_most_of_its_title_bar_off_screen_moves_fully_onto_the_monitor()
    {
        var saved = new WindowPlacement(1700, 200, 1400, 700, Maximized: false);

        saved.FitTo([Primary]).ShouldBe(saved with { Left = 1920 - 1400 });
    }

    [Fact]
    public void A_window_larger_than_its_monitor_is_shrunk_into_the_work_area()
    {
        var saved = new WindowPlacement(10, 10, 2500, 1300, Maximized: false);

        saved.FitTo([Primary]).ShouldBe(new WindowPlacement(0, 0, 1920, 1040, Maximized: false));
    }

    [Fact]
    public void A_tiny_window_grows_to_the_minimum_size()
    {
        var saved = new WindowPlacement(100, 100, 50, 20, Maximized: false);

        saved.FitTo([Primary]).ShouldBe(saved with { Width = WindowPlacement.MinWidth, Height = WindowPlacement.MinHeight });
    }

    [Fact]
    public void Without_monitors_nothing_is_restored()
    {
        new WindowPlacement(100, 80, 1400, 900, Maximized: false).FitTo([]).ShouldBeNull();
    }

    [Fact]
    public void The_default_window_is_centred_in_the_work_area()
    {
        WindowPlacement.Centered(RightOfPrimary).ShouldBe(new WindowPlacement(1920 + 580, 250, 1400, 900, Maximized: false));
    }

    [Fact]
    public void The_default_window_shrinks_to_a_small_work_area()
    {
        WindowPlacement.Centered(new Rectangle(0, 0, 1280, 720)).ShouldBe(new WindowPlacement(0, 0, 1280, 720, Maximized: false));
    }

    [Fact]
    public void A_centred_window_keeps_a_given_size()
    {
        WindowPlacement.Centered(Primary, 1000, 800).ShouldBe(new WindowPlacement(460, 120, 1000, 800, Maximized: false));
    }

    [Fact]
    public void A_maximised_window_reaching_over_the_edge_of_its_monitor_stays_there()
    {
        var normal = new WindowPlacement(100, 80, 1400, 900, Maximized: true);

        normal.FollowMaximized(new Rectangle(-8, -8, 1936, 1056), [Primary, RightOfPrimary]).ShouldBe(normal);
    }

    [Fact]
    public void Normal_bounds_shrink_into_the_smaller_monitor_of_the_maximised_window()
    {
        var normal = new WindowPlacement(2000, 300, 2400, 1000, Maximized: true);

        normal.FollowMaximized(Primary, [Primary, RightOfPrimary])
            .ShouldBe(new WindowPlacement(0, 40, 1920, 1000, Maximized: true));
    }

    [Fact]
    public void Normal_bounds_on_no_monitor_move_to_the_one_of_the_maximised_window()
    {
        var normal = new WindowPlacement(-3000, 50, 1400, 900, Maximized: true);

        normal.FollowMaximized(RightOfPrimary, [Primary, RightOfPrimary])
            .ShouldBe(new WindowPlacement(1920, 50, 1400, 900, Maximized: true));
    }

    [Fact]
    public void Without_monitors_a_maximised_window_keeps_its_normal_bounds()
    {
        var normal = new WindowPlacement(100, 80, 1400, 900, Maximized: true);

        normal.FollowMaximized(Primary, []).ShouldBe(normal);
    }

    [Fact]
    public void A_window_shrinks_to_a_monitor_without_moving()
    {
        new WindowPlacement(26, 23, 2500, 900, Maximized: true).ShrinkTo(Primary)
            .ShouldBe(new WindowPlacement(26, 23, 1920, 900, Maximized: true));
    }

    [Fact]
    public void A_window_over_two_monitors_belongs_to_the_one_with_more_of_its_title_bar()
    {
        var saved = new WindowPlacement(1700, 100, 2300, 1200, Maximized: false);

        saved.FitTo([Primary, RightOfPrimary]).ShouldBe(saved with { Left = 1920 });
        saved.FitTo([RightOfPrimary, Primary]).ShouldBe(saved with { Left = 1920 });
    }
}
