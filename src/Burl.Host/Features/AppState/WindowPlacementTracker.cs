using System.Drawing;

namespace Burl.Host.Features.AppState;

/// <summary>
/// Follows the window's moves, resizes and maximise state. While the window is maximised or minimised, its normal
/// bounds stay the last ones it had before (a minimised window reports an off-screen position on Windows).
/// </summary>
internal sealed class WindowPlacementTracker
{
    private WindowPlacement? _last;
    private (Rectangle Bounds, IReadOnlyList<Rectangle> WorkAreas)? _maximized;

    /// <summary>The normal bounds as they were, except that they go along with a maximised window to its monitor.</summary>
    public WindowPlacement? Placement => _maximized is { } maximized
        ? _last?.FollowMaximized(maximized.Bounds, maximized.WorkAreas)
        : _last;

    /// <summary>Starts from the placement the window was opened with, which is known before the window reports it.</summary>
    public void Start(WindowPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);

        _last = placement;
        _maximized = null;
    }

    /// <param name="bounds">The window's current bounds.</param>
    /// <param name="maximized">Whether the window is maximised now.</param>
    /// <param name="minimized">Whether the window is minimised now.</param>
    /// <param name="workAreas">The work areas of the current monitors; none when the window does not know its position.</param>
    public void Update(Rectangle bounds, bool maximized, bool minimized, IReadOnlyList<Rectangle> workAreas)
    {
        if (minimized)
        {
            return;
        }

        var hasBounds = bounds is { Width: > 0, Height: > 0 };
        if (maximized)
        {
            _last = _last is null ? null : _last with { Maximized = true };
            _maximized = hasBounds ? (bounds, workAreas) : _maximized;
        }
        else
        {
            _last = hasBounds
                ? new WindowPlacement(bounds.Left, bounds.Top, bounds.Width, bounds.Height, Maximized: false)
                : _last is null ? null : _last with { Maximized = false };
            _maximized = null;
        }
    }
}
