using Burl.Host.Features.App;

namespace Burl.Host.Tests.Features;

public sealed class WindowCloseGuardTests
{
    [Fact]
    public void Closes_without_unsaved_changes()
    {
        var notifications = new AppNotifications();
        using var ui = notifications.Subscribe();
        var guard = new WindowCloseGuard(notifications);

        guard.AllowClose().ShouldBeTrue();
        guard.ReportUnsavedChanges(true);
        guard.ReportUnsavedChanges(false);
        guard.AllowClose().ShouldBeTrue();
        ui.Names.TryRead(out _).ShouldBeFalse();
    }

    [Fact]
    public void Asks_the_ui_about_unsaved_changes_until_the_close_is_confirmed()
    {
        var notifications = new AppNotifications();
        using var ui = notifications.Subscribe();
        var guard = new WindowCloseGuard(notifications);
        guard.ReportUnsavedChanges(true);

        guard.AllowClose().ShouldBeFalse();
        ui.Names.TryRead(out var name).ShouldBeTrue();
        name.ShouldBe(AppNotifications.CloseRequested);

        guard.Confirm();
        guard.AllowClose().ShouldBeTrue();
    }

    [Fact]
    public void Closes_when_no_ui_is_connected_to_answer()
    {
        var guard = new WindowCloseGuard(new AppNotifications());
        guard.ReportUnsavedChanges(true);

        guard.AllowClose().ShouldBeTrue();
    }
}
