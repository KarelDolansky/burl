using Burl.Core.Repositories;
using Burl.Core.SharedIndexes;
using Burl.Core.Writing;
using Burl.Host.Features.Settings;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Burl.Host.Features.Repositories;

/// <summary>The offer of <c>core.checkStat=minimal</c> in a repository that git on Windows and git in WSL both use.</summary>
internal static class SharedIndexEndpoints
{
    public static IEndpointRouteBuilder MapSharedIndexEndpoints(this IEndpointRouteBuilder app)
    {
        var repo = app.MapGroup("/api/repos/{repoId}/shared-index").WithTags("Repositories");

        repo.MapGet("/", GetAsync)
            .WithName("GetSharedIndex")
            .WithDescription("Whether to offer core.checkStat=minimal: git of another system has written the index, the repository's own config does not set core.checkStat, and the user has not declined.");

        repo.MapPost("/minimal-check", SetMinimalCheckAsync)
            .WithName("SetMinimalCheck")
            .WithDescription("Sets core.checkStat=minimal in the repository's config. 409 writes-not-allowed when the repository defines programs and is not trusted, 409 repository-locked.");

        repo.MapPost("/declined", DeclineAsync)
            .WithName("DeclineMinimalCheck")
            .WithDescription("Does not offer it for this repository and its worktrees again.");

        return app;
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="sharedIndexes">Knows the repositories another system uses.</param>
    /// <param name="settings">The settings file.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<SharedIndexInfo> GetAsync(string repoId, RepositoryRegistry registry, SharedIndexService sharedIndexes, SettingsStore settings, CancellationToken cancellationToken)
    {
        var repository = registry.Get(repoId);
        return new SharedIndexInfo(
            !await settings.KeepsFileCheckAsync(repository.CommonLocation, cancellationToken)
            && await sharedIndexes.NeedsMinimalCheckAsync(repository, cancellationToken));
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<NoContent> SetMinimalCheckAsync(string repoId, RepositoryRegistry registry, RepositoryWriter writer, CancellationToken cancellationToken)
    {
        await SharedIndexService.SetMinimalCheckAsync(writer, registry.Get(repoId), cancellationToken);
        return TypedResults.NoContent();
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="settings">The settings file.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<NoContent> DeclineAsync(string repoId, RepositoryRegistry registry, SettingsStore settings, CancellationToken cancellationToken)
    {
        await settings.KeepFileCheckAsync(registry.Get(repoId).CommonLocation, cancellationToken);
        return TypedResults.NoContent();
    }
}

/// <summary>State of a repository that git of two systems may use.</summary>
/// <param name="OffersMinimalCheck">Whether to offer <c>core.checkStat=minimal</c>.</param>
public sealed record SharedIndexInfo(bool OffersMinimalCheck);
