using Burl.Host.Frontend;
using Burl.Host.Hosting;

namespace Burl.Host.Features.App;

internal static class AppEndpoints
{
    public static IEndpointRouteBuilder MapAppEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/app").WithTags("App");

        group.MapGet("/info", (AppInfo info) => TypedResults.Ok(new AppInfoResponse(info.Version)))
            .WithName("GetAppInfo");

        group.MapPost("/ready", (FrontendReadySignal signal) =>
            {
                signal.SignalReady();
                return TypedResults.NoContent();
            })
            .WithName("ReportFrontendReady");

        return app;
    }
}

/// <summary>Basic information about the running application.</summary>
/// <param name="Version">Semantic version of the build.</param>
public sealed record AppInfoResponse(string Version);
