using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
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

        group.MapGet("/info", (AppInfo info, IFolderPicker folderPicker) =>
                TypedResults.Ok(new AppInfoResponse(info.Version, folderPicker.IsAvailable)))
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
            .WithSummary("Server-sent events: ready, then launch-requested whenever a later launch was forwarded.");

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
public sealed record AppInfoResponse(string Version, bool CanPickFolder);

/// <param name="Path">The chosen directory; <see langword="null"/> when the user cancelled.</param>
public sealed record PickedFolder(string? Path);
