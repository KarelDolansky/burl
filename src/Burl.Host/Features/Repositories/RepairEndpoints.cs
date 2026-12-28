using Burl.Core.Repair;
using Burl.Core.Repositories;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Burl.Host.Features.Repositories;

/// <summary>Repairs what a power failure damaged in a repository.</summary>
internal static class RepairEndpoints
{
    public static IEndpointRouteBuilder MapRepairEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/repos/repair-head", RepairHeadAsync)
            .WithTags("Repair")
            .WithName("RepairHead")
            .WithDescription("Writes the damaged HEAD of a repository that cannot be opened (409 head-damaged with the branches). It starts no program. 409 repair-outdated when HEAD is not damaged any more or the branch is none of them, 409 damaged-files-not-copied when Burl cannot keep a copy.");

        var repo = app.MapGroup("/api/repos/{repoId}").WithTags("Repair");

        repo.MapGet("/repair", (string repoId, RepositoryRegistry registry, CancellationToken cancellationToken) => RepairService.InspectAsync(registry.Get(repoId), cancellationToken))
            .WithName("InspectDamage")
            .WithDescription("Damaged and missing objects and the state of the index, with what can bring them back. It reads all objects that are in no pack, and changes nothing. 409 head-damaged when it needs POST /api/repos/repair-head first, 409 head-unreadable when the branch names no commit any more, refs-damaged and config-damaged as elsewhere.");

        repo.MapPost("/repair", (string repoId, RepairRequest request, RepositoryRegistry registry, RepairService repairs, CancellationToken cancellationToken) =>
                repairs.RepairAsync(registry.Get(repoId), request, cancellationToken))
            .WithName("RepairRepository")
            .WithDescription("Repairs what the user has agreed to. Copies of the damaged files are kept for a while; files of the working tree stay as they are. 409 repair-outdated when something else is damaged, and nothing is done, 409 writes-not-allowed like every write, 409 disk-full, 409 damaged-files-not-copied when Burl cannot keep the copies.");

        repo.MapPost("/repair/undo", UndoAsync)
            .WithName("UndoRepair")
            .WithDescription("Brings the damaged HEAD or index of a repair back; restored objects stay. 404 repair-not-found when its copies have expired, 409 repair-undo-conflict when the files have changed since, and nothing is done.");

        repo.MapPost("/repair/check", (string repoId, RepositoryRegistry registry, RepairService repairs, CancellationToken cancellationToken) =>
                repairs.CheckAsync(registry.Get(repoId), cancellationToken))
            .WithName("CheckRepository")
            .WithDescription("What git fsck says about all commits, directories and files that the repository needs. It changes nothing; in a large repository it takes minutes.");

        return app;
    }

    private static async Task<HeadRepaired> RepairHeadAsync(RepairHeadRequest request, HeadRepair repair, CancellationToken cancellationToken) =>
        new(await repair.RepairAsync(request.Path, request.Branch, request.Commit, cancellationToken));

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The repair.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="repairs">Repairs and undoes repairs.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<NoContent> UndoAsync(string repoId, UndoRepairRequest request, RepositoryRegistry registry, RepairService repairs, CancellationToken cancellationToken)
    {
        await repairs.UndoAsync(registry.Get(repoId), request.Id, cancellationToken);
        return TypedResults.NoContent();
    }
}

/// <param name="Path">A folder of the repository.</param>
/// <param name="Branch">The branch that HEAD names, without <c>refs/heads/</c>.</param>
/// <param name="Commit">The commit of 409 head-damaged instead of a branch.</param>
public sealed record RepairHeadRequest(string Path, string? Branch, string? Commit);

/// <param name="Id">Names the repair in the undo request.</param>
public sealed record HeadRepaired(string Id);

/// <param name="Id">The id of the repair.</param>
public sealed record UndoRepairRequest(string Id);
