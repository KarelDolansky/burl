using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Writing;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Burl.Host.Features.Repositories;

/// <summary>Write operations on the working tree and the index.</summary>
internal static class ChangeEndpoints
{
    public static IEndpointRouteBuilder MapChangeEndpoints(this IEndpointRouteBuilder app)
    {
        var repo = app.MapGroup("/api/repos/{repoId}").WithTags("Changes");

        repo.MapPost("/stage", StageAsync)
            .WithName("StagePaths")
            .WithDescription("Stages files or directories as they are in the working tree (git add --all), deletions included. 409 when the repository is not trusted to be changed or another git process holds its index.");

        repo.MapPost("/unstage", UnstageAsync)
            .WithName("UnstagePaths")
            .WithDescription("Puts the index entries of files or directories back to HEAD (git reset -- paths); HEAD and the working tree stay.");

        return app;
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The paths.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<NoContent> StageAsync(
        string repoId,
        PathsRequest request,
        RepositoryRegistry registry,
        RepositoryWriter writer,
        CancellationToken cancellationToken)
    {
        await StagingService.StageAsync(writer, registry.Get(repoId), request.Paths, cancellationToken);
        return TypedResults.NoContent();
    }

    /// <inheritdoc cref="StageAsync"/>
    private static async Task<NoContent> UnstageAsync(
        string repoId,
        PathsRequest request,
        RepositoryRegistry registry,
        RepositoryWriter writer,
        CancellationToken cancellationToken)
    {
        await StagingService.UnstageAsync(writer, registry.Get(repoId), request.Paths, cancellationToken);
        return TypedResults.NoContent();
    }
}

/// <param name="Paths">Repository-relative files or directories; a directory may end with <c>/</c>.</param>
public sealed record PathsRequest(IReadOnlyList<string> Paths);
