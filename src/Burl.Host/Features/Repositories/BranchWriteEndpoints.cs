using Burl.Core.Branches;
using Burl.Core.Repositories;
using Burl.Core.Writing;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Burl.Host.Features.Repositories;

/// <summary>Write operations on local branches and HEAD.</summary>
internal static class BranchWriteEndpoints
{
    public static IEndpointRouteBuilder MapBranchWriteEndpoints(this IEndpointRouteBuilder app)
    {
        var repo = app.MapGroup("/api/repos/{repoId}").WithTags("Branches");

        repo.MapPost("/branches/switch", SwitchAsync)
            .WithName("SwitchBranch")
            .WithDescription("Switches the working tree to a local branch; local changes stay. 422 git-refused with git's explanation when they would be overwritten.");

        repo.MapPost("/detach", DetachAsync)
            .WithName("DetachHead")
            .WithDescription("Checks out a commit without a branch (detached HEAD). 422 git-refused when local changes would be overwritten.");

        repo.MapPost("/branches", CreateAsync)
            .WithName("CreateBranch")
            .WithDescription("Creates a local branch at a commit id or full ref name, optionally switching to it. A branch created from refs/remotes/… tracks it. 422 git-refused when the name exists.");

        repo.MapPost("/branches/delete", DeleteAsync)
            .WithName("DeleteBranch")
            .WithDescription("Deletes a local branch. 409 branch-not-merged when it has unmerged commits and force is not set; 422 git-refused for the checked-out branch.");

        repo.MapPost("/branches/rename", RenameAsync)
            .WithName("RenameBranch")
            .WithDescription("Renames a local branch with its upstream and reflog. 422 git-refused when the new name exists.");

        return app;
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The branch.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<NoContent> SwitchAsync(string repoId, SwitchBranchRequest request, RepositoryRegistry registry, RepositoryWriter writer, CancellationToken cancellationToken)
    {
        await BranchService.SwitchAsync(writer, registry.Get(repoId), request.Branch, cancellationToken);
        return TypedResults.NoContent();
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The commit.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<NoContent> DetachAsync(string repoId, DetachRequest request, RepositoryRegistry registry, RepositoryWriter writer, CancellationToken cancellationToken)
    {
        await BranchService.DetachAsync(writer, registry.Get(repoId), request.Commit, cancellationToken);
        return TypedResults.NoContent();
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The new branch.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<NoContent> CreateAsync(string repoId, CreateBranchRequest request, RepositoryRegistry registry, RepositoryWriter writer, CancellationToken cancellationToken)
    {
        await BranchService.CreateAsync(writer, registry.Get(repoId), request.Name, request.StartPoint, request.SwitchTo ?? false, cancellationToken);
        return TypedResults.NoContent();
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The branch.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<NoContent> DeleteAsync(string repoId, DeleteBranchRequest request, RepositoryRegistry registry, RepositoryWriter writer, CancellationToken cancellationToken)
    {
        await BranchService.DeleteAsync(writer, registry.Get(repoId), request.Branch, request.Force ?? false, cancellationToken);
        return TypedResults.NoContent();
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The branch and its new name.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<NoContent> RenameAsync(string repoId, RenameBranchRequest request, RepositoryRegistry registry, RepositoryWriter writer, CancellationToken cancellationToken)
    {
        await BranchService.RenameAsync(writer, registry.Get(repoId), request.Branch, request.NewName, cancellationToken);
        return TypedResults.NoContent();
    }
}

/// <param name="Branch">Local branch name without <c>refs/heads/</c>.</param>
public sealed record SwitchBranchRequest(string Branch);

/// <param name="Commit">Full or abbreviated commit id.</param>
public sealed record DetachRequest(string Commit);

/// <param name="Name">The new branch's name.</param>
/// <param name="StartPoint">A commit id or a full ref name (<c>refs/heads/…</c>, <c>refs/remotes/…</c>, <c>refs/tags/…</c>).</param>
/// <param name="SwitchTo">Switch to the new branch.</param>
public sealed record CreateBranchRequest(string Name, string StartPoint, bool? SwitchTo);

/// <param name="Branch">Local branch name without <c>refs/heads/</c>.</param>
/// <param name="Force">Delete it even when its commits are not merged.</param>
public sealed record DeleteBranchRequest(string Branch, bool? Force);

/// <param name="Branch">Local branch name without <c>refs/heads/</c>.</param>
/// <param name="NewName">The new name.</param>
public sealed record RenameBranchRequest(string Branch, string NewName);
