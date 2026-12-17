using Burl.Core.Repositories;
using Burl.Host.Features.Settings;
using Burl.Host.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Burl.Host.Features.Repositories;

/// <summary>Favourite branches of a repository, listed first in the branch tree and kept in the settings.</summary>
internal static class FavouriteEndpoints
{
    public const int MaxFavourites = 500;
    private const int MaxRefLength = 1024;

    public static IEndpointRouteBuilder MapFavouriteEndpoints(this IEndpointRouteBuilder app)
    {
        var repo = app.MapGroup("/api/repos/{repoId}/favourites").WithTags("History");

        repo.MapGet("/", (string repoId, RepositoryRegistry registry, SettingsStore store, CancellationToken cancellationToken) =>
                store.GetFavouritesAsync(registry.Get(repoId).CommonDirectory, cancellationToken))
            .WithName("GetFavourites")
            .WithDescription("Full names of the refs marked as favourite in this repository; its worktrees share them.");

        repo.MapPut("/", SetAsync)
            .WithName("SetFavourites")
            .WithDescription("Replaces the favourite refs; 400 when a name is not a full ref name or the list is too long.");

        return app;
    }

    private static async Task<Results<Ok<IReadOnlyList<string>>, ProblemHttpResult>> SetAsync(
        string repoId,
        FavouriteRefs body,
        RepositoryRegistry registry,
        SettingsStore store,
        CancellationToken cancellationToken)
    {
        var refs = body.Refs.Distinct(StringComparer.Ordinal).ToList();
        if (refs.Count > MaxFavourites || refs.Any(name => !name.StartsWith("refs/", StringComparison.Ordinal) || name.Length > MaxRefLength))
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Invalid favourites",
                detail: $"Favourites are at most {MaxFavourites} full ref names (refs/…) of at most {MaxRefLength} characters.",
                type: ProblemTypes.Base + "invalid-favourites");
        }

        return TypedResults.Ok(await store.SetFavouritesAsync(registry.Get(repoId).CommonDirectory, refs, cancellationToken));
    }
}

/// <summary>The favourite refs of a repository.</summary>
/// <param name="Refs">Full ref names, in the order they were marked.</param>
public sealed record FavouriteRefs(IReadOnlyList<string> Refs);
