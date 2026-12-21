using Burl.Core.Compare;
using Burl.Core.Repositories;

namespace Burl.Host.Features.Repositories;

internal static class CompareEndpoints
{
    public static IEndpointRouteBuilder MapCompareEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGroup("/api/repos/{repoId}").WithTags("Compare")
            .MapGet("/compare", CompareAsync)
            .WithName("Compare")
            .WithDescription("The files that differ between two refs and their merge base; the commits in the range come from `/log?ref=a..b` or `/log?ref=a...b`.");
        return app;
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="a">The first revision.</param>
    /// <param name="b">The second revision.</param>
    /// <param name="mode">Two-dot compares the two commits, three-dot compares from their merge base; three-dot when absent.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static Task<Comparison> CompareAsync(
        string repoId,
        string a,
        string b,
        CompareMode? mode,
        RepositoryRegistry registry,
        CancellationToken cancellationToken) =>
        CompareService.CompareAsync(registry.Get(repoId), a, b, mode ?? CompareMode.ThreeDot, cancellationToken);
}
