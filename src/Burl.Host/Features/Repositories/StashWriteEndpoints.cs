using Burl.Core.Repositories;
using Burl.Core.Stashes;
using Burl.Core.Writing;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Burl.Host.Features.Repositories;

/// <param name="Message">The stash message; omit or leave blank for git's own.</param>
/// <param name="IncludeUntracked">Also stash untracked files. Ignored with <paramref name="Paths"/>, whose untracked files are always stashed.</param>
/// <param name="Paths">Stash only the changes of these files or directories; omit for all changes.</param>
/// <param name="EvenIfFiltered">Stash also files that come back without what a filter leaves out (<c>filtered-away</c>).</param>
public sealed record StashPushRequest(string? Message, bool? IncludeUntracked, IReadOnlyList<string>? Paths = null, bool? EvenIfFiltered = null);

/// <param name="Created">False when there was nothing to stash.</param>
public sealed record StashPushResponse(bool Created);

/// <param name="Commit">The stash's commit id from <c>GET /stashes</c>.</param>
/// <param name="Pop">Drop the stash once it applied without conflicts.</param>
/// <param name="RestoreIndex">Stage again what was staged when the stash was made (default true).</param>
public sealed record StashApplyRequest(string Commit, bool? Pop, bool? RestoreIndex);

/// <param name="Commit">The stash's commit id.</param>
public sealed record StashDropRequest(string Commit);

/// <summary>Changes that no list of git shows.</summary>
/// <param name="Commit">The <c>leftStash</c> of <c>GET /status</c>, or a stash of <c>GET /stashes</c> that is not listed.</param>
public sealed record StashKeepRequest(string Commit);

/// <summary>Write operations on stashes.</summary>
internal static class StashWriteEndpoints
{
    public static IEndpointRouteBuilder MapStashWriteEndpoints(this IEndpointRouteBuilder app)
    {
        var repo = app.MapGroup("/api/repos/{repoId}/stashes").WithTags("Stashes");

        repo.MapPost(string.Empty, PushAsync)
            .WithName("PushStash")
            .WithDescription("Saves the local changes, or those of the given paths, as a stash and cleans the working tree. created is false when there was nothing to stash; 409 path-not-stashable when a path has a staged deletion, no longer exists or is a repository of its own, or when git would leave it changed because a .gitattributes goes into the same stash, or would bring it back otherwise, because a changed one does not, or because a new one comes back later; 409 operation-not-stashable when all changes are to be stashed while a merge, cherry-pick or revert waits for its commit; 409 files-in-the-way when the stash would not have files that are in place of a tracked one; 409 marked-files-changed like merge, 409 binary-as-text with the paths when git would bring binary files back with other bytes, because .gitattributes calls them text, 409 always-changed with the paths when git could not bring the stash back, because it takes these files for changed right after it has written them, 409 renamed-in-case with the paths when it could not, because these are new names that differ from the tracked ones only in letter case, which the disk does not tell apart, 409 filtered-away with the paths when a filter leaves out or changes a part of these files, which the stash would not bring back, unless evenIfFiltered, 409 files-held, names-too-long, contents-not-downloaded, contents-damaged, filter-failed and disk-full like switching.");

        repo.MapPost("/apply", ApplyAsync)
            .WithName("ApplyStash")
            .WithDescription("Applies a stash, and drops it when pop is set and it applied cleanly. conflicts is true when files are left to resolve; 409 stash-index-conflict when the staged part cannot be restored, because a file has other changes, or with git before 2.98 while anything else is staged; 409 stash-files-in-the-way when its untracked files exist already; 409 local-changes-in-the-way with the paths when it writes files with local changes and also has untracked files, or git is older than 2.37; nothing is applied then; 409 files-in-the-way, files-held, names-too-long, contents-not-downloaded, contents-damaged, filter-failed and disk-full like switching; 409 binary-as-text with the paths when it applied, but git damaged binary files that .gitattributes calls text, and it is still in the list; 409 always-changed with the paths when it is not applied, because git takes these files for changed whatever they have; 409 renamed-in-case with the paths when it is not applied, because without restoreIndex git would have these files under two names that the disk does not tell apart; 409 stash-not-dropped when it applied and is still in the list, also because a file is not there, has other line endings that git does not see, or could not be compared; 404 stash-not-found.");

        repo.MapPost("/drop", DropAsync)
            .WithName("DropStash")
            .WithDescription("Deletes a stash. 404 stash-not-found when it no longer exists; 409 stash-not-dropped when other programs kept changing the list.");

        repo.MapPost("/keep", KeepAsync)
            .WithName("KeepStash")
            .WithDescription("Adds the changes that git put aside for a merge and did not bring back (leftStash of the status), or a stash that is missing in the list of git (isListed false), to the list of stashes. No file changes. 404 stash-not-found when git has none or others put aside now, a merge in progress brings them back, or the stash is in the list; 422 git-refused when git does not add it.");

        return app;
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">Message and whether to include untracked files.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<StashPushResponse> PushAsync(string repoId, StashPushRequest request, RepositoryRegistry registry, RepositoryWriter writer, CancellationToken cancellationToken) =>
        new(request.Paths is { } paths
            ? await StashWriteService.PushPathsAsync(writer, registry.Get(repoId), request.Message, paths, request.EvenIfFiltered ?? false, cancellationToken)
            : await StashWriteService.PushAsync(writer, registry.Get(repoId), request.Message, request.IncludeUntracked ?? false, request.EvenIfFiltered ?? false, cancellationToken));

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The stash and how to apply it.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static Task<StashApplyResult> ApplyAsync(string repoId, StashApplyRequest request, RepositoryRegistry registry, RepositoryWriter writer, CancellationToken cancellationToken) =>
        StashWriteService.ApplyAsync(writer, registry.Get(repoId), request.Commit, request.Pop ?? false, request.RestoreIndex ?? true, cancellationToken);

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The stash.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<NoContent> DropAsync(string repoId, StashDropRequest request, RepositoryRegistry registry, RepositoryWriter writer, CancellationToken cancellationToken)
    {
        await StashWriteService.DropAsync(writer, registry.Get(repoId), request.Commit, cancellationToken);
        return TypedResults.NoContent();
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The changes.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<NoContent> KeepAsync(string repoId, StashKeepRequest request, RepositoryRegistry registry, RepositoryWriter writer, CancellationToken cancellationToken)
    {
        await StashWriteService.KeepAsync(writer, registry.Get(repoId), request.Commit, cancellationToken);
        return TypedResults.NoContent();
    }
}
