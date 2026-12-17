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

    /// <summary>The default size, centred in a monitor's work area and shrunk to fit it.</summary>
    public static WindowPlacement Centered(Rectangle workArea)
    {
        var width = Math.Min(DefaultWidth, workArea.Width);
        var height = Math.Min(DefaultHeight, workArea.Height);
        return new WindowPlacement(
            workArea.Left + ((workArea.Width - width) / 2),
            workArea.Top + ((workArea.Height - height) / 2),
            width,
            height,
            Maximized: false);
    }

    /// <summary>
    /// The placement to restore on the current monitors (their work areas), or <see langword="null"/> when the saved
    /// window could not be reached: its top edge is on no monitor, for example after a monitor was disconnected.
    /// A window larger than its monitor's work area is shrunk and moved into it.
    /// </summary>
    public WindowPlacement? FitTo(IReadOnlyList<Rectangle> workAreas)
    {
        ArgumentNullException.ThrowIfNull(workAreas);

        var titleStrip = new Rectangle(Left, Top, Math.Max(Width, 0), VisibleTitleHeight);
        Rectangle? monitor = null;
        foreach (var area in workAreas)
        {
            var visible = Rectangle.Intersect(area, titleStrip);
            if (visible.Width >= Math.Min(VisibleTitleWidth, Width) && visible.Height >= VisibleTitleHeight)
            {
                monitor = area;
                break;
            }
        }

        if (monitor is not { } target)
        {
            return null;
        }

        var width = Math.Clamp(Width, Math.Min(MinWidth, target.Width), target.Width);
        var height = Math.Clamp(Height, Math.Min(MinHeight, target.Height), target.Height);
        var left = Math.Clamp(Left, target.Left, target.Right - width);
        var top = Math.Clamp(Top, target.Top, target.Bottom - height);
        return this with { Left = left, Top = top, Width = width, Height = height };
    }
}
