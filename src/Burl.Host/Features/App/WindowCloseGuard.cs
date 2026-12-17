namespace Burl.Host.Features.App;

/// <summary>
/// Keeps the window open while the UI holds unsaved edits (4.9 Unsaved changes on exit). Closing the window then asks
/// the UI instead (<c>close-requested</c>), which closes it through <c>POST /api/app/close</c> once the user decided.
/// </summary>
internal sealed class WindowCloseGuard(AppNotifications notifications)
{
    private volatile bool _unsavedChanges;
    private volatile bool _confirmed;

    /// <summary>What the UI last reported (<c>PUT /api/app/unsaved-changes</c>).</summary>
    public void ReportUnsavedChanges(bool present) => _unsavedChanges = present;

    /// <summary>
    /// Whether the window may close now. Otherwise the UI was asked to decide. A UI that is not connected cannot
    /// answer, so the window closes.
    /// </summary>
    public bool AllowClose() =>
        _confirmed || !_unsavedChanges || notifications.Publish(AppNotifications.CloseRequested) == 0;

    /// <summary>The next close needs no confirmation: the user decided, or the application is stopping.</summary>
    public void Confirm() => _confirmed = true;
}
