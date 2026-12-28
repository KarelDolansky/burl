using System.Drawing;

namespace Burl.Host.Features.AppState;

/// <summary>
/// Follows the window's moves, resizes and maximise state. While the window is maximised or minimised, its normal
/// bounds stay the last ones it had before (a minimised window reports an off-screen position on Windows), except that
/// they follow a maximised window to another monitor.
/// </summary>
internal sealed class WindowPlacementTracker
{
    private bool _maximized;
    private WindowPlacement? _normal;

    public WindowPlacement? Placement => _normal is null ? null : _normal with { Maximized = _maximized };

    /// <summary>Starts from the placement the window was opened with, which is known before the window reports it.</summary>
    public void Start(WindowPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);

        _normal = placement;
        _maximized = placement.Maximized;
    }

    /// <param name="bounds">The window's current bounds.</param>
    /// <param name="maximized">Whether the window is maximised now.</param>
    /// <param name="minimized">Whether the window is minimised now.</param>
    /// <param name="workAreas">The work areas of the current monitors.</param>
    public void Update(Rectangle bounds, bool maximized, bool minimized, IReadOnlyList<Rectangle> workAreas)
    {
        if (minimized)
        {
            return;
        }

        _maximized = maximized;
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        _normal = maximized
            ? _normal?.FollowMaximized(bounds, workAreas)
            : new WindowPlacement(bounds.Left, bounds.Top, bounds.Width, bounds.Height, Maximized: false);
    }
}
