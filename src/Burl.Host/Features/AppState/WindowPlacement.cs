using System.Drawing;

namespace Burl.Host.Features.AppState;

/// <summary>Where the window was: its normal (not maximised) bounds in screen pixels, and whether it was maximised.</summary>
public sealed record WindowPlacement(int Left, int Top, int Width, int Height, bool Maximized)
{
    public const int DefaultWidth = 1400;

    public const int DefaultHeight = 900;

    public const int MinWidth = 640;

    public const int MinHeight = 400;

    /// <summary>How much of the top edge must lie on a monitor for the window to count as reachable.</summary>
    public const int VisibleTitleWidth = 120;

    public const int VisibleTitleHeight = 32;

    /// <summary>A window centred in a monitor's work area and shrunk to fit it.</summary>
    public static WindowPlacement Centered(Rectangle workArea, int width = DefaultWidth, int height = DefaultHeight)
    {
        var sized = new WindowPlacement(workArea.Left, workArea.Top, width, height, Maximized: false).Into(workArea);
        return sized with
        {
            Left = workArea.Left + ((workArea.Width - sized.Width) / 2),
            Top = workArea.Top + ((workArea.Height - sized.Height) / 2),
        };
    }

    /// <summary>
    /// The placement to restore on the current monitors (their work areas), or <see langword="null"/> when the saved
    /// window could not be reached: its top edge is on no monitor, for example after a monitor was disconnected. A window
    /// over several monitors belongs to the one that shows most of its top edge.
    /// A window larger than its monitor's work area is shrunk and moved into it.
    /// </summary>
    public WindowPlacement? FitTo(IReadOnlyList<Rectangle> workAreas)
    {
        ArgumentNullException.ThrowIfNull(workAreas);

        var titleStrip = new Rectangle(Left, Top, Math.Max(Width, 0), VisibleTitleHeight);
        Rectangle? monitor = null;
        var enough = Math.Max(Math.Min(VisibleTitleWidth, Width), 1);
        foreach (var area in workAreas)
        {
            var visible = Rectangle.Intersect(area, titleStrip);
            if (visible.Width >= enough && visible.Height >= VisibleTitleHeight)
            {
                enough = visible.Width + 1;
                monitor = area;
            }
        }

        if (monitor is not { } target)
        {
            return null;
        }

        return Into(target);
    }

    /// <summary>
    /// The placement of a window that is now maximised as <paramref name="maximized"/>: its normal bounds go along to
    /// that monitor, in the same place on it, as the system can move a maximised window without restoring it first.
    /// </summary>
    public WindowPlacement FollowMaximized(Rectangle maximized, IReadOnlyList<Rectangle> workAreas)
    {
        ArgumentNullException.ThrowIfNull(workAreas);

        var now = MonitorOf(maximized, workAreas);
        var before = MonitorOf(new Rectangle(Left, Top, Width, Height), workAreas);
        if (now is not { } target || now == before)
        {
            return this;
        }

        var origin = before ?? target;
        return (this with { Left = Left - origin.Left + target.Left, Top = Top - origin.Top + target.Top }).Into(target);
    }

    /// <summary>The work area that shows the largest part of a window.</summary>
    private static Rectangle? MonitorOf(Rectangle window, IReadOnlyList<Rectangle> workAreas)
    {
        Rectangle? monitor = null;
        long largest = 0;
        foreach (var area in workAreas)
        {
            var visible = Rectangle.Intersect(area, window);
            var size = (long)visible.Width * visible.Height;
            if (size > largest)
            {
                largest = size;
                monitor = area;
            }
        }

        return monitor;
    }

    /// <summary>The placement in a size that fits a monitor's work area.</summary>
    public WindowPlacement ShrinkTo(Rectangle workArea) => this with
    {
        Width = Math.Clamp(Width, Math.Min(MinWidth, workArea.Width), workArea.Width),
        Height = Math.Clamp(Height, Math.Min(MinHeight, workArea.Height), workArea.Height),
    };

    private WindowPlacement Into(Rectangle workArea)
    {
        var sized = ShrinkTo(workArea);
        return sized with
        {
            Left = Math.Clamp(Left, workArea.Left, workArea.Right - sized.Width),
            Top = Math.Clamp(Top, workArea.Top, workArea.Bottom - sized.Height),
        };
    }
}
