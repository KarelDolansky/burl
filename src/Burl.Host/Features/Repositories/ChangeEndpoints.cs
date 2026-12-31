using Burl.Core.Committing;
using Burl.Core.Diff;
using Burl.Core.Git;
using Burl.Core.Operations;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Writing;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace Burl.Host.Features.Repositories;

/// <summary>Write operations on the working tree and the index.</summary>
internal static class ChangeEndpoints
{
    public static IEndpointRouteBuilder MapChangeEndpoints(this IEndpointRouteBuilder app)
    {
        var repo = app.MapGroup("/api/repos/{repoId}").WithTags("Changes");

        repo.MapPost("/stage", StageAsync)
            .WithName("StagePaths")
            .WithDescription("Stages files or directories as they are in the working tree (git add --all), deletions included. 409 when the repository is not trusted to be changed or another git process holds its index. 409 files-in-the-way with the paths when a file is in place of a folder, or the other way round, and git would drop another staged file with it that the folder does not have any more; nothing is staged then. 409 objects-damaged with the paths when object files of the repository are empty or half written, as after a power failure: git would take their contents for stored, so nothing is done, like in every write that stores something. 409 staged-otherwise with the paths when everything is staged, but some of it not as it is in the folder: binary files that .gitattributes calls text have other bytes, and of a repository inside this one there is only the id of its commit. The paths of the same failure are not staged when they are one file with another tracked one, because the disk does not tell upper and lower case apart, or a tracked file under a new name that differs only in that, or when they are links that the working tree has as text files (core.symlinks=false) and their new content is no path.");

        repo.MapPost("/unstage", UnstageAsync)
            .WithName("UnstagePaths")
            .WithDescription("Puts the index entries of files or directories back to HEAD (git reset -- paths); HEAD and the working tree stay. 409 files-in-the-way with the paths when a file was deleted after it was staged, because what is staged is its only copy, 409 head-unreadable like the status.");

        repo.MapPost("/stage-lines", StageLinesAsync)
            .WithName("StageLines")
            .WithDescription("Stages selected lines of a file's working-tree changes (git apply --cached). The hunks are the ones the user saw (index → working tree, no whitespace ignored); 409 diff-changed when the file's diff is different now, 409 lines-not-applied when git cannot apply the lines alone, 409 staged-otherwise when git would not stage the file as a whole either, 400 for a new, deleted, renamed or binary file.");

        repo.MapPost("/unstage-lines", UnstageLinesAsync)
            .WithName("UnstageLines")
            .WithDescription("Puts selected lines of a file's staged changes back to HEAD (git apply --cached --reverse); the hunks are HEAD → index. Same failures as stage-lines, and 409 files-in-the-way like unstage.");

        repo.MapPost("/discard", DiscardAsync)
            .WithName("DiscardChanges")
            .WithDescription("Discards unstaged changes: tracked files go back to their index version, untracked files are deleted; ignored files, staged changes and submodules stay. The files are copied first, so the discard can be undone; 413 when they are too large to copy, unless withoutBackup is set. stillChanged names the files that git takes for changed all the same, because the repository does not have them in the form that .gitattributes asks for; a commit ends that. 409 files-held, names-too-long, contents-not-downloaded, contents-damaged, filter-failed and disk-full like switching a branch. 400 for a conflicted path, a nested repository or a tracked file under a new name that differs only in letter case, which the disk does not tell apart.");

        repo.MapGet("/discard", (string repoId, RepositoryRegistry registry, RepositoryWriter writer, DiscardBackupStore backups, CancellationToken cancellationToken) =>
                DiscardService.ListAsync(writer, backups, registry.Get(repoId), cancellationToken))
            .WithName("GetDiscards")
            .WithDescription("The discards of the working tree that can still be undone, newest first. Their copies are kept for 7 days, or until newer ones need the space. interrupted names the step that did not run to its end, because Burl or the computer stopped or the end could not be recorded; the paths are then the files that are not as they were before the discard.");

        repo.MapPost("/discard/{backupId}/undo", UndoDiscardAsync)
            .WithName("UndoDiscard")
            .WithDescription("Puts the files of a discard back. 409 discard-undo-conflict when one of them changed since, or was left by an interrupted discard with content that git does not have, 409 files-held and disk-full like switching a branch (nothing is put back then), 404 when the discard is unknown, expired or already undone.");

        repo.MapPost("/commit", CommitAsync)
            .WithName("Commit")
            .WithDescription("Commits what is staged, or replaces the last commit with it (amend). The repository's hooks run. 400 for an empty message, 409 branch-changed when another branch than the given one is checked out, 409 operation-moved-on when a merge or another operation has started or ended since, 409 head-moved when the commit to replace is not HEAD any more, 409 commits-not-downloaded when it is the oldest one of a shallow clone, 409 identity-missing when user.name or user.email is not set, 409 conflicts-unresolved with the paths in conflict, 409 files-in-the-way when the commit ends a merge whose automatic stash (merge.autoStash) would overwrite files that git does not track, 409 binary-as-text like continuing a rebase when git would damage the changes of that stash or has damaged them, 409 changes-put-aside like merge, also when git was stopped before it brought them back, 409 head-unreadable like the status, 409 operation-damaged with the path when a merge or cherry-pick would lose its second parent or author because of a damaged file, 422 commit-refused when git does not commit (nothing staged, a hook failed, the commit could not be signed) with git's or the hook's output.");

        repo.MapGet("/commit-message", (string repoId, RepositoryRegistry registry, CancellationToken cancellationToken) =>
                CommitMessageService.ReadAsync(registry.Get(repoId), cancellationToken))
            .WithName("GetCommitMessageHelp")
            .WithDescription("The commit template without comment lines, and the messages of the last commits. A template set by the repository's own config is read only from the working tree.");

        repo.MapPost("/commit/undo", UndoCommitAsync)
            .WithName("UndoCommit")
            .WithDescription("Takes the last commit off the current branch (git reset --soft to its parent); its changes stay staged, and its message is returned. The branch and the commit are the ones the user saw: 409 branch-changed when another branch is checked out, 409 head-moved when HEAD is another commit, 409 commit-published when a remote branch contains it unless evenIfPublished is set, 409 operation-in-progress, 409 commits-not-downloaded for the oldest commit of a shallow clone, 422 commit-not-undoable for the first commit or a merge.");

        return app;
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The commit to undo.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static Task<UndoneCommit> UndoCommitAsync(
        string repoId,
        UndoCommitRequest request,
        RepositoryRegistry registry,
        RepositoryWriter writer,
        CancellationToken cancellationToken) =>
        UndoCommitService.UndoAsync(writer, registry.Get(repoId), request.Branch, request.Commit, request.EvenIfPublished ?? false, cancellationToken);

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The message and the commit to replace.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="drafts">Holds the message while it is written.</param>
    /// <param name="options">Time limit of hooks.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<CommitResult> CommitAsync(
        string repoId,
        CommitRequest request,
        RepositoryRegistry registry,
        RepositoryWriter writer,
        CommitDraftStore drafts,
        IOptions<GitOptions> options,
        CancellationToken cancellationToken)
    {
        var repository = registry.Get(repoId);
        var result = await CommitService.CommitAsync(
            writer,
            repository,
            request.Branch,
            request.Operation is { } operation ? new SeenOperation(operation, request.StoppedAt) : null,
            request.Message,
            request.Amends,
            options.Value.HookTimeout,
            cancellationToken);
        await drafts.ForgetAsync(repository.Location, request.Message);
        return result;
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The paths.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="backups">Keeps the copies for undo.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static Task<DiscardResult> DiscardAsync(
        string repoId,
        DiscardRequest request,
        RepositoryRegistry registry,
        RepositoryWriter writer,
        DiscardBackupStore backups,
        CancellationToken cancellationToken) =>
        DiscardService.DiscardAsync(writer, backups, registry.Get(repoId), request.Paths, request.WithoutBackup ?? false, cancellationToken);

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="backupId">Id from the discard's result.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="backups">Keeps the copies for undo.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<NoContent> UndoDiscardAsync(
        string repoId,
        string backupId,
        RepositoryRegistry registry,
        RepositoryWriter writer,
        DiscardBackupStore backups,
        CancellationToken cancellationToken)
    {
        await DiscardService.UndoAsync(writer, backups, registry.Get(repoId), backupId, cancellationToken);
        return TypedResults.NoContent();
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

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The file and the selected lines.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<NoContent> StageLinesAsync(
        string repoId,
        LinesRequest request,
        RepositoryRegistry registry,
        RepositoryWriter writer,
        CancellationToken cancellationToken)
    {
        await LineStagingService.StageLinesAsync(writer, registry.Get(repoId), request.Path, request.ToSelection(), cancellationToken);
        return TypedResults.NoContent();
    }

    /// <inheritdoc cref="StageLinesAsync"/>
    private static async Task<NoContent> UnstageLinesAsync(
        string repoId,
        LinesRequest request,
        RepositoryRegistry registry,
        RepositoryWriter writer,
        CancellationToken cancellationToken)
    {
        await LineStagingService.UnstageLinesAsync(writer, registry.Get(repoId), request.Path, request.ToSelection(), cancellationToken);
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

/// <param name="Paths">Repository-relative files or directories; a directory may end with <c>/</c>.</param>
/// <param name="WithoutBackup">Discard without keeping a copy for undo (after the user agreed to a 413).</param>
public sealed record DiscardRequest(IReadOnlyList<string> Paths, bool? WithoutBackup);

/// <param name="Branch">The branch shown as the current one; null when none was checked out.</param>
/// <param name="Message">The commit message as written; surrounding whitespace is removed.</param>
/// <param name="Amends">Full id of the commit to replace: the one HEAD pointed to when the user asked. Null adds a commit.</param>
/// <param name="Operation">The operation shown as in progress; null when none was.</param>
/// <param name="StoppedAt">Full id of the commit it was shown to have stopped at, or of the merged one; omit when none was.</param>
public sealed record CommitRequest(string? Branch, string Message, string? Amends, OperationInProgress? Operation, string? StoppedAt);

/// <param name="Branch">The branch shown as the current one; null when none was checked out.</param>
/// <param name="Commit">Full id of the commit to undo: the one HEAD pointed to when the user asked.</param>
/// <param name="EvenIfPublished">Undo it although a remote branch contains it.</param>
public sealed record UndoCommitRequest(string? Branch, string Commit, bool? EvenIfPublished);

/// <param name="Path">The file.</param>
/// <param name="Hunks">The hunks of the diff the lines were selected in.</param>
/// <param name="Removed">Selected removed lines, numbered on the old side.</param>
/// <param name="Added">Selected added lines, numbered on the new side.</param>
public sealed record LinesRequest(string Path, IReadOnlyList<Hunk> Hunks, IReadOnlyList<int> Removed, IReadOnlyList<int> Added)
{
    public LineSelection ToSelection() => new(Hunks, Removed, Added);
}
