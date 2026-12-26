using Burl.Core.Branches;
using Burl.Core.Repositories;
using Burl.Core.Writing;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Burl.Host.Features.Repositories;

/// <summary>Write operations on local branches, tags and HEAD.</summary>
internal static class BranchWriteEndpoints
{
    public static IEndpointRouteBuilder MapBranchWriteEndpoints(this IEndpointRouteBuilder app)
    {
        var repo = app.MapGroup("/api/repos/{repoId}").WithTags("Branches");

        repo.MapPost("/branches/switch", SwitchAsync)
            .WithName("SwitchBranch")
            .WithDescription("Switches the working tree to a local branch; local changes stay. 409 commits-left-behind with the last commit and their count when HEAD has commits without a branch that no branch or tag has, unless leftCommit names it. 422 git-refused with git's explanation when they would be overwritten, 409 files-in-the-way with the paths when ignored or other untracked files would be, or staged ones for which a folder comes in place of a file or the other way round. 409 files-held with the paths when another program has a file open that git would replace or delete, and nothing is done; 409 names-too-long with the paths when git cannot create a file, and nothing is done; 409 contents-not-downloaded with git's output when a partial clone does not have the new files and cannot download them, and nothing is done; 409 contents-damaged with the paths when git cannot read the new content of a file or the one it replaces, as after a power failure, and nothing is done; 409 filter-failed with the output when a filter that the repository needs for the new files fails, and nothing is done; 409 disk-full with neededBytes and freeBytes when the new files may not fit on the disk, and nothing is done; 409 files-not-written with git's output when git found one of these only while it ran. 409 branch-changed or head-moved when another program switches to another branch or moves this one before git starts, and nothing is done, like in every write that works on the checked-out branch. 409 names-shared when the disk does not tell upper and lower case apart and git has the file of another branch for this one, also in every such write.");

        repo.MapPost("/detach", DetachAsync)
            .WithName("DetachHead")
            .WithDescription("Checks out a commit without a branch (detached HEAD). 422 git-refused when local changes would be overwritten, 409 commits-left-behind, files-in-the-way, files-held, names-too-long, contents-not-downloaded, contents-damaged, filter-failed and disk-full like switching.");

        repo.MapPost("/branches", CreateAsync)
            .WithName("CreateBranch")
            .WithDescription("Creates a local branch at a commit id or full ref name, optionally switching to it. A branch created from refs/remotes/… tracks it. When git cannot read HEAD (head-unreadable), switching changes neither files nor the index, and 409 operation-in-progress during an operation. 422 git-refused when the name exists, 409 name-collides when it differs from another name, or from its folder, only in letter case and the disk does not tell it apart, names-shared for such a start point, 409 commits-left-behind, files-in-the-way, files-held, names-too-long, contents-not-downloaded, contents-damaged, filter-failed and disk-full like switching.");

        repo.MapPost("/branches/delete", DeleteAsync)
            .WithName("DeleteBranch")
            .WithDescription("Deletes a local branch. 409 branch-not-merged when it has unmerged commits and none is named, branch-moved when it is at another commit; names-shared like switching; 422 git-refused for the checked-out branch.");

        repo.MapPost("/branches/rename", RenameAsync)
            .WithName("RenameBranch")
            .WithDescription("Renames a local branch with its upstream and reflog. 422 git-refused when the new name exists, 409 name-collides like creating, names-shared like switching.");

        repo.MapPost("/reset", ResetAsync)
            .WithName("ResetBranch")
            .WithDescription("Moves the current branch to a commit. The changes of the commits that leave it stay staged, stay unstaged, or go away (git reset --soft, --mixed or --keep, never --hard). 409 branch-changed when another branch than the given one is checked out, 409 head-moved when HEAD is not the given commit, 409 commit-published when a remote branch contains a commit that leaves unless evenIfPublished is set, 409 operation-in-progress, 409 files-in-the-way, files-held, names-too-long, contents-not-downloaded, contents-damaged, filter-failed and disk-full like switching, files-in-the-way also with files that were changed after they were staged unless the changes stay staged, 422 git-refused when local changes would be lost.");

        repo.MapPost("/tags", CreateTagAsync)
            .WithName("CreateTag")
            .WithDescription("Tags a commit; with a message as an annotated tag. 422 git-refused when the tag exists, 409 name-collides like a branch, identity-missing.");

        repo.MapPost("/tags/delete", DeleteTagAsync)
            .WithName("DeleteTag")
            .WithDescription("Deletes a tag of this repository; a pushed one stays on the remote. 409 tag-moved when it points at another commit than the given one, names-shared like a branch.");

        return app;
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The branch.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<NoContent> SwitchAsync(string repoId, SwitchBranchRequest request, RepositoryRegistry registry, RepositoryWriter writer, CancellationToken cancellationToken)
    {
        await BranchService.SwitchAsync(writer, registry.Get(repoId), request.Branch, request.LeftCommit, cancellationToken);
        return TypedResults.NoContent();
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The commit.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<NoContent> DetachAsync(string repoId, DetachRequest request, RepositoryRegistry registry, RepositoryWriter writer, CancellationToken cancellationToken)
    {
        await BranchService.DetachAsync(writer, registry.Get(repoId), request.Commit, request.LeftCommit, cancellationToken);
        return TypedResults.NoContent();
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The new branch.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<NoContent> CreateAsync(string repoId, CreateBranchRequest request, RepositoryRegistry registry, RepositoryWriter writer, CancellationToken cancellationToken)
    {
        await BranchService.CreateAsync(writer, registry.Get(repoId), request.Name, request.StartPoint, request.SwitchTo ?? false, request.LeftCommit, cancellationToken);
        return TypedResults.NoContent();
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">Where to move the branch.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<NoContent> ResetAsync(string repoId, ResetRequest request, RepositoryRegistry registry, RepositoryWriter writer, CancellationToken cancellationToken)
    {
        await ResetService.ResetAsync(writer, registry.Get(repoId), request.Branch, request.Head, request.Target, request.Mode, request.EvenIfPublished ?? false, cancellationToken);
        return TypedResults.NoContent();
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The new tag.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<NoContent> CreateTagAsync(string repoId, CreateTagRequest request, RepositoryRegistry registry, RepositoryWriter writer, CancellationToken cancellationToken)
    {
        await TagService.CreateAsync(writer, registry.Get(repoId), request.Name, request.Commit, request.Message, cancellationToken);
        return TypedResults.NoContent();
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The tag.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<NoContent> DeleteTagAsync(string repoId, DeleteTagRequest request, RepositoryRegistry registry, RepositoryWriter writer, CancellationToken cancellationToken)
    {
        await TagService.DeleteAsync(writer, registry.Get(repoId), request.Name, request.Commit, cancellationToken);
        return TypedResults.NoContent();
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The branch.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<NoContent> DeleteAsync(string repoId, DeleteBranchRequest request, RepositoryRegistry registry, RepositoryWriter writer, CancellationToken cancellationToken)
    {
        await BranchService.DeleteAsync(writer, registry.Get(repoId), request.Branch, request.UnmergedCommit, cancellationToken);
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
/// <param name="LeftCommit">The commit that 409 commits-left-behind named: switch although no branch or tag has it.</param>
public sealed record SwitchBranchRequest(string Branch, string? LeftCommit);

/// <param name="Commit">Full or abbreviated commit id.</param>
/// <param name="LeftCommit">The commit that 409 commits-left-behind named: check out although no branch or tag has it.</param>
public sealed record DetachRequest(string Commit, string? LeftCommit);

/// <param name="Name">The new branch's name.</param>
/// <param name="StartPoint">A commit id or a full ref name (<c>refs/heads/…</c>, <c>refs/remotes/…</c>, <c>refs/tags/…</c>).</param>
/// <param name="SwitchTo">Switch to the new branch.</param>
/// <param name="LeftCommit">The commit that 409 commits-left-behind named: switch although no branch or tag has it.</param>
public sealed record CreateBranchRequest(string Name, string StartPoint, bool? SwitchTo, string? LeftCommit);

/// <param name="Branch">Local branch name without <c>refs/heads/</c>.</param>
/// <param name="UnmergedCommit">The commit that 409 branch-not-merged named: delete the branch although it is not merged, if it is still there.</param>
public sealed record DeleteBranchRequest(string Branch, string? UnmergedCommit);

/// <param name="Branch">Local branch name without <c>refs/heads/</c>.</param>
/// <param name="NewName">The new name.</param>
public sealed record RenameBranchRequest(string Branch, string NewName);

/// <param name="Branch">The branch shown as the current one; null when none was checked out.</param>
/// <param name="Head">Full id of the commit HEAD pointed to when the user asked.</param>
/// <param name="Target">Id of the commit to move the branch to.</param>
/// <param name="Mode">What happens to the changes of the commits that leave the branch.</param>
/// <param name="EvenIfPublished">Move it although a remote branch contains commits that leave it.</param>
public sealed record ResetRequest(string? Branch, string Head, string Target, ResetMode Mode, bool? EvenIfPublished);

/// <param name="Name">Name of the new tag.</param>
/// <param name="Commit">Id of the commit to tag.</param>
/// <param name="Message">Message of an annotated tag; omit for a plain one.</param>
public sealed record CreateTagRequest(string Name, string Commit, string? Message);

/// <param name="Name">Name of the tag.</param>
/// <param name="Commit">Full id of the commit the user saw it at.</param>
public sealed record DeleteTagRequest(string Name, string Commit);
