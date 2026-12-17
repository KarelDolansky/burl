using Microsoft.AspNetCore.Http.HttpResults;

namespace Burl.Host.Features.Updates;

internal static class UpdateEndpoints
{
    public static IEndpointRouteBuilder MapUpdateEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/app/update").WithTags("App");

        group.MapGet("/", (UpdateService updates) => TypedResults.Ok(updates.Status))
            .WithName("GetUpdateStatus");

        group.MapPost("/check", async (UpdateService updates, CancellationToken cancellationToken) =>
                TypedResults.Ok(await updates.CheckAsync(cancellationToken)))
            .WithName("CheckForUpdates")
            .WithDescription("Checks for a newer release now; a development build answers that it does not update.");

        group.MapPost("/restart", RestartToUpdate)
            .WithName("RestartToUpdate")
            .WithDescription("Downloads the available release, then closes Burl; the updater applies it and starts Burl again.");

        return app;
    }

    private static Results<Accepted, ProblemHttpResult> RestartToUpdate(UpdateService updates) =>
        updates.StartRestartToUpdate()
            ? TypedResults.Accepted((string?)null)
            : TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "No update to install",
                detail: "No newer release is available, or an update is already under way.",
                type: Hosting.ProblemTypes.Base + "no-update");
}
