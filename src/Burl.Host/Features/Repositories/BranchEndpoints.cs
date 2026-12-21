using Burl.Core.Repositories;
using Burl.Core.Stashes;
using Burl.Core.Submodules;
using Burl.Core.Worktrees;

namespace Burl.Host.Features.Repositories;

internal static class BranchEndpoints
{
    public static IEndpointRouteBuilder MapBranchEndpoints(this IEndpointRouteBuilder app)
    {
        var repo = app.MapGroup("/api/repos/{repoId}").WithTags("Branches");

        repo.MapGet("/stashes", (string repoId, RepositoryRegistry registry, CancellationToken cancellationToken) =>
                StashService.ListAsync(registry.Get(repoId), cancellationToken))
            .WithName("GetStashes")
            .WithDescription("Stashes, newest first, with the commit of each and of its untracked part; their changes come from `/commit/{revision}`.");

        repo.MapGet("/worktrees", (string repoId, RepositoryRegistry registry, CancellationToken cancellationToken) =>
                WorktreeService.ListAsync(registry.Get(repoId), cancellationToken))
            .WithName("GetWorktrees")
            .WithDescription("The main worktree first, then the linked worktrees, each with its HEAD, branch and lock state.");

        repo.MapGet("/submodules", (string repoId, RepositoryRegistry registry, CancellationToken cancellationToken) =>
                SubmoduleService.ListAsync(registry.Get(repoId), cancellationToken))
            .WithName("GetSubmodules")
            .WithDescription("Submodules of the working tree with their state; none in a bare repository.");

        return app;
    }
}
