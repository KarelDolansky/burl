using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using Burl.Host.Editor;
using Burl.Host.Frontend;
using Burl.Host.Hosting;
using Burl.Host.Shell;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Burl.Host.Features.App;

internal static class AppEndpoints
{
    public static IEndpointRouteBuilder MapAppEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/app").WithTags("App");

        group.MapGet("/info", (AppInfo info, IFolderPicker folderPicker, IAppShell shell) =>
                TypedResults.Ok(new AppInfoResponse(info.Version, folderPicker.IsAvailable, shell.IsOnWayland)))
            .WithName("GetAppInfo");

        group.MapPost("/ready", (FrontendReadySignal signal) =>
            {
                signal.SignalReady();
                return TypedResults.NoContent();
            })
            .WithName("ReportFrontendReady");

        group.MapPost("/launch-requests/take", (LaunchRequests requests) => requests.TakeAll())
            .WithName("TakeLaunchRequests")
            .WithDescription("Returns the repositories Burl was started for and forgets them.");

        group.MapGet("/events", (AppNotifications notifications, IHostApplicationLifetime lifetime, CancellationToken cancellationToken) =>
                TypedResults.ServerSentEvents(StreamAsync(notifications.Subscribe(), cancellationToken).EndWhenStopping(lifetime)))
            .WithName("GetAppEvents")
            .WithSummary("Server-sent events: ready, then launch-requested whenever a later launch was forwarded, "
                + "and close-requested when the window is closed while the UI reported unsaved edits.");

        group.MapGet("/damaged-files", (DamagedFiles files) => files.List())
            .WithName("GetDamagedFiles")
            .WithDescription("Files of the user's configuration that could not be read in this session. Burl went on with the defaults and kept the damaged file. The event damaged-files-changed announces changes of the list.");

        group.MapDelete("/damaged-files", (DamagedFiles files) =>
            {
                files.Dismiss();
                return TypedResults.NoContent();
            })
            .WithName("DismissDamagedFiles")
            .WithDescription("Forgets the list, after the user has seen it.");

        group.MapPost("/open-web-page", OpenWebPage)
            .WithName("OpenWebPage")
            .WithDescription("Opens an https page on github.com in the default browser. 400 web-page-not-allowed for any other URL; 422 web-page-not-opened when no browser starts.");

        group.MapPut("/unsaved-changes", (UnsavedChangesReport report, WindowCloseGuard guard) =>
            {
                guard.ReportUnsavedChanges(report.HasUnsavedChanges);
                return TypedResults.NoContent();
            })
            .WithName("ReportUnsavedChanges")
            .WithDescription("While the UI reports unsaved edits, closing the window sends close-requested instead.");

        group.MapPost("/close", CloseWindow)
            .WithName("CloseWindow")
            .WithDescription("Closes the window without asking again, after the user decided about unsaved edits.");

        group.MapPost("/pick-folder", PickFolderAsync)
            .WithName("PickFolder")
            .WithDescription("Shows the native folder dialog of the window.");

        return app;
    }

    private static async IAsyncEnumerable<SseItem<string>> StreamAsync(
        AppNotifications.Subscription subscription,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using (subscription)
        {
            yield return new SseItem<string>(string.Empty, "ready");
            await foreach (var name in subscription.Names.ReadAllAsync(cancellationToken))
            {
                yield return new SseItem<string>(string.Empty, name);
            }
        }
    }

    private static Results<NoContent, ProblemHttpResult> CloseWindow(IAppShell shell) =>
        shell.Close()
            ? TypedResults.NoContent()
            : TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "No window",
                detail: "Only the window can be closed this way; a browser tab is closed by the browser.",
                type: ProblemTypes.Base + "no-window");

    private static Results<NoContent, ProblemHttpResult> OpenWebPage(OpenWebPageRequest request, WebPageOpener opener)
    {
        if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var url) || !WebPageOpener.IsAllowed(url))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Page not allowed",
                detail: $"Burl opens only https pages on {Core.GitHub.GitHubRepository.Host}.",
                type: ProblemTypes.Base + "web-page-not-allowed");
        }

        try
        {
            opener.Open(url);
            return TypedResults.NoContent();
        }
        catch (EditorLaunchException e)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status422UnprocessableEntity,
                title: "Page not opened",
                detail: e.Message,
                type: ProblemTypes.Base + "web-page-not-opened");
        }
    }

    private static async Task<Results<Ok<PickedFolder>, ProblemHttpResult>> PickFolderAsync(IFolderPicker folderPicker)
    {
        if (!folderPicker.IsAvailable)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "No folder dialog",
                detail: "The folder dialog is available only in the window, not in the browser mode.",
                type: ProblemTypes.Base + "no-folder-dialog");
        }

        return TypedResults.Ok(new PickedFolder(await folderPicker.PickFolderAsync("Open repository")));
    }
}

/// <summary>Basic information about the running application.</summary>
/// <param name="Version">Semantic version of the build.</param>
/// <param name="CanPickFolder">A native folder dialog is available (window mode).</param>
/// <param name="IsOnWayland">The window is in a Wayland session, where only the preference RememberMonitor brings it back to its monitor.</param>
public sealed record AppInfoResponse(string Version, bool CanPickFolder, bool IsOnWayland);

/// <param name="Url">An https page on github.com.</param>
public sealed record OpenWebPageRequest(string Url);

/// <param name="HasUnsavedChanges">Some edit in the UI is not saved.</param>
public sealed record UnsavedChangesReport(bool HasUnsavedChanges);

/// <param name="Path">The chosen directory; <see langword="null"/> when the user cancelled.</param>
public sealed record PickedFolder(string? Path);
