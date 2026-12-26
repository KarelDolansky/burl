using Burl.Core.Remotes;
using Burl.Core.Writing;
using Burl.Host.Features.Remotes;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Burl.Host.Features.Repositories;

/// <param name="Source">URL (<c>https://</c>, <c>ssh://</c>, <c>host:path</c>) or absolute path of the repository to clone.</param>
/// <param name="ParentDirectory">Absolute path of the folder the clone is created in.</param>
/// <param name="Name">Name of the clone's own folder.</param>
/// <param name="OperationId">Id the client subscribed to for progress (letters, digits and '-', at most 64).</param>
public sealed record CloneRequest(string Source, string ParentDirectory, string Name, string? OperationId);

/// <param name="Directory">Absolute path of the folder to make a repository; it is created when it does not exist.</param>
public sealed record InitializeRequest(string Directory);

/// <param name="Path">Full path of the new repository, to open it.</param>
public sealed record CreatedRepository(string Path);

/// <summary>Creates repositories. The client opens them afterwards like any other.</summary>
internal static class RepositoryCreationEndpoints
{
    private const string CloneScope = "clone";

    public static IEndpointRouteBuilder MapRepositoryCreationEndpoints(this IEndpointRouteBuilder app)
    {
        var repos = app.MapGroup("/api/repos").WithTags("Repositories");

        repos.MapPost("/clone", CloneAsync)
            .WithName("CloneRepository")
            .WithDescription("Clones a repository into a new or empty folder; submodules are not cloned. Aborting the request cancels the clone and removes what it wrote. 409 directory-not-usable when the folder is not empty, 422 with git's output when git fails: clone-not-checked-out when the repository is there without all of its files, names-collide with the paths when the file system takes the names of some files for the same.");

        repos.MapGet("/clone/{operationId}/progress", (
                string operationId,
                OperationProgressHub hub,
                IHostApplicationLifetime lifetime,
                CancellationToken cancellationToken) =>
                OperationProgressStream.Subscribe(hub, CloneScope, operationId, lifetime, cancellationToken))
            .WithName("GetCloneProgress")
            .WithSummary("Server-sent events: ready, then progress (git's latest progress line and percentage) until the clone with this id ends.");

        repos.MapPost("/init", InitializeAsync)
            .WithName("InitializeRepository")
            .WithDescription("Creates an empty repository in a folder (git init); files in it stay. 409 directory-not-usable when it already is a repository.");

        return app;
    }

    private static async Task<CreatedRepository> CloneAsync(
        CloneRequest request,
        RepositoryCreator creator,
        OperationProgressHub hub,
        CancellationToken cancellationToken)
    {
        if (!Path.IsPathFullyQualified(request.ParentDirectory))
        {
            throw new ArgumentException("Type the full path of the folder.");
        }

        if (request.Name is "" or "." or ".." || request.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException($"'{request.Name}' is not a folder name.");
        }

        using var progress = OperationProgressStream.Publish(hub, CloneScope, request.OperationId);
        return new CreatedRepository(await creator.CloneAsync(request.Source, Path.Combine(request.ParentDirectory, request.Name), progress, cancellationToken));
    }

    private static async Task<CreatedRepository> InitializeAsync(InitializeRequest request, RepositoryCreator creator, CancellationToken cancellationToken) =>
        new(await creator.InitializeAsync(request.Directory, cancellationToken));
}
