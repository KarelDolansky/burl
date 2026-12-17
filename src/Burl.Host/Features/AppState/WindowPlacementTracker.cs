using System.Drawing;

namespace Burl.Host.Features.AppState;

/// <summary>
/// Follows the window's moves, resizes and maximise state. While the window is maximised or minimised, its normal
/// bounds stay the last ones it had before (a minimised window reports an off-screen position on Windows).
/// </summary>
internal sealed class WindowPlacementTracker
{
    private Rectangle? _normalBounds;
    private bool _maximized;

    public WindowPlacement? Placement => _normalBounds is { } bounds
        ? new WindowPlacement(bounds.Left, bounds.Top, bounds.Width, bounds.Height, _maximized)
        : null;

    /// <summary>Starts from the placement the window was opened with, which is known before the window reports it.</summary>
    public void Start(WindowPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(placement);

        _normalBounds = new Rectangle(placement.Left, placement.Top, placement.Width, placement.Height);
        _maximized = placement.Maximized;
    }

    /// <param name="bounds">The window's current bounds.</param>
    /// <param name="maximized">Whether the window is maximised now.</param>
    /// <param name="minimized">Whether the window is minimised now.</param>
    public void Update(Rectangle bounds, bool maximized, bool minimized)
    {
        if (minimized)
        {
            return;
        }

        _maximized = maximized;
        if (!maximized && bounds.Width > 0 && bounds.Height > 0)
        {
            _normalBounds = bounds;
        }
    }
}
