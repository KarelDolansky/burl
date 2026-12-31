using Burl.Core.Git;
using Burl.Core.Operations;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Storage;
using Burl.Core.Writing;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace Burl.Host.Features.Repositories;

/// <param name="Branch">The branch the user saw as the current one.</param>
/// <param name="Revision">A commit id or a full ref name.</param>
public sealed record StartOperationRequest(string Branch, string Revision);

/// <param name="Operation">The operation that was shown.</param>
/// <param name="StoppedAt">Full id of the commit it was shown to have stopped at; omit when none was.</param>
public sealed record OperationStepRequest(OperationInProgress Operation, string? StoppedAt);

/// <param name="Operation">The operation that was shown.</param>
/// <param name="StoppedAt">Full id of the commit it was shown to have stopped at; omit when none was.</param>
/// <param name="WithoutBackup">Skip even if the files are too large to copy.</param>
public sealed record SkipCommitRequest(OperationInProgress Operation, string? StoppedAt, bool? WithoutBackup);

/// <param name="Operation">The operation that was shown.</param>
/// <param name="StoppedAt">Full id of the commit it was shown to have stopped at, or of the merged one; omit when none was.</param>
/// <param name="WithoutBackup">Abort even if the files are too large to copy.</param>
public sealed record AbortOperationRequest(OperationInProgress Operation, string? StoppedAt, bool? WithoutBackup);

/// <param name="Branch">The branch shown as the current one; null when none was checked out.</param>
/// <param name="Head">Full id of the commit shown as HEAD.</param>
/// <param name="Steps">Every commit from the oldest one to edit to HEAD, each once, in the new order, oldest first.</param>
/// <param name="EvenIfPublished">Edit commits although a remote branch contains them.</param>
public sealed record EditHistoryRequest(string? Branch, string Head, IReadOnlyList<HistoryEditStep> Steps, bool? EvenIfPublished);

/// <param name="Paths">Conflicted paths, relative to the top level.</param>
/// <param name="Side">The version to keep.</param>
/// <param name="WithoutBackup">Replace the files even if they are too large to copy.</param>
public sealed record TakeSideRequest(IReadOnlyList<string> Paths, ConflictSide Side, bool? WithoutBackup);

/// <param name="Paths">Conflicted paths about to be marked as resolved, relative to the top level.</param>
public sealed record ConflictMarkersRequest(IReadOnlyList<string> Paths);

/// <param name="Paths">The given conflicted paths whose file still has conflict markers.</param>
public sealed record ConflictMarkersResponse(IReadOnlyList<string> Paths);

/// <summary>Merge, rebase, cherry-pick and revert: start, state, continue, skip, abort, and resolving conflicted files with one side.</summary>
internal static class OperationEndpoints
{
    public static IEndpointRouteBuilder MapOperationEndpoints(this IEndpointRouteBuilder app)
    {
        var repo = app.MapGroup("/api/repos/{repoId}").WithTags("Operations");

        repo.MapGet("/operation", (string repoId, RepositoryRegistry registry, CancellationToken cancellationToken) => OperationDetails.ReadAsync(registry.Get(repoId), cancellationToken))
            .WithName("GetOperation")
            .WithDescription("The operation in progress: the merged, cherry-picked or reverted commit and the prepared message, or the rebased branch, its target and the step.");

        repo.MapPost("/merge", MergeAsync)
            .WithName("Merge")
            .WithDescription("Merges a commit into the current branch with git's message. stoppedIn is Merge when conflicts are left to resolve; 409 operation-in-progress, 409 branch-changed when the current branch is not the given one, 409 files-in-the-way, files-held, names-too-long, contents-not-downloaded, contents-damaged, filter-failed and disk-full like switching, also when something is in place of any tracked file, 409 local-changes-in-the-way with the paths when something is staged or the merge changes files with changes, 409 marked-files-changed with the paths when git could throw away changes that git update-index --assume-unchanged hides, 409 marked-files-reset when git gave up the merge and reset such files, and they could not be put back: the message says where their changes are, 409 binary-as-text, always-changed, renamed-in-case and filtered-away like a stash when git may have to put local changes aside; binary-as-text also after a merge that is done, when git damaged the changes that it brought back, and a stash has them as they were, 409 commits-not-downloaded when a shallow clone does not have the commits that git needs for it, 409 identity-missing when user.name or user.email is not set, 409 changes-put-aside with the stash's commit when git put local changes aside (merge.autoStash, rebase.autoStash) and did not bring them back, or without a version that was only staged, or Burl could not find out whether they came back as they were, also after a merge that is done, and they are in the list of stashes now, 409 operation-stopped with git's output when it stopped for another reason and is still in progress.");

        repo.MapPost("/rebase", RebaseAsync)
            .WithName("Rebase")
            .WithDescription("Rebases the current branch onto a commit. stoppedIn is Rebase when it stopped at a conflict; 409 branch-changed, files-in-the-way, files-held, names-too-long, contents-not-downloaded, contents-damaged, filter-failed, disk-full, binary-as-text, always-changed, renamed-in-case, filtered-away, commits-not-downloaded, identity-missing, changes-put-aside and operation-stopped like merge.");

        repo.MapGet("/history-edit", ReadHistoryAsync)
            .WithName("GetEditableHistory")
            .WithDescription("The commits from HEAD back to a commit, newest first with their messages, to edit. 422 history-not-editable when a merge is among them or the commit is not among the last commits of the current branch.");

        repo.MapPost("/history-edit", EditHistoryAsync)
            .WithName("EditHistory")
            .WithDescription("Rewords, squashes, reorders and drops the last commits of the current branch (git rebase --interactive with Burl's steps). stoppedIn is Rebase when a step conflicts; 409 files-in-the-way, files-held, names-too-long, contents-not-downloaded, contents-damaged, filter-failed, disk-full, binary-as-text, always-changed, renamed-in-case, filtered-away and operation-stopped like merge. 409 branch-changed when another branch than the given one is checked out, 409 head-moved when HEAD is another commit, 409 commit-published when a remote branch has commits that change unless evenIfPublished is set, 409 commits-not-downloaded when the oldest commit of a shallow clone would change. 422 history-not-editable like reading them, and when the history would start with a commit that changes files of the commits before it.");

        repo.MapPost("/cherry-pick", CherryPickAsync)
            .WithName("CherryPick")
            .WithDescription("Applies one commit on top of the current branch. stoppedIn is CherryPick when conflicts are left to resolve and commit; 409 branch-changed, files-in-the-way, files-held, names-too-long, contents-not-downloaded, contents-damaged, filter-failed, disk-full, local-changes-in-the-way, commits-not-downloaded and operation-stopped like merge, 409 nothing-to-apply when the branch has the changes already, 422 git-refused for a merge commit.");

        repo.MapPost("/revert", RevertAsync)
            .WithName("Revert")
            .WithDescription("Adds a commit that takes the changes of an earlier one back. Same answers as cherry-pick, with stoppedIn Revert, and 409 revert-not-committed when its changes are staged but git could not commit them.");

        repo.MapPost("/operation/continue", ContinueAsync)
            .WithName("ContinueOperation")
            .WithDescription("Continues the rebase with each commit's message, or a cherry-pick or revert of several commits with the next one. 409 conflicts-unresolved with the paths still conflicted, 409 commit-pending when the commit a cherry-pick or revert stopped at is not made yet, 409 operation-moved-on when it stopped at another commit than the given one or another operation is in progress, 409 files-in-the-way, files-held, names-too-long, contents-not-downloaded, contents-damaged, filter-failed, disk-full, local-changes-in-the-way and operation-stopped like merge; the files that an automatic stash of the rebase brings back count too. 409 binary-as-text like merge, before the write when git would damage the changes that it has put aside; 409 changes-put-aside like merge. 409 operation-damaged with the path when a file in which git keeps the state of the operation is empty or damaged, as after a power failure: git would leave out commits or changes and report success.");

        repo.MapPost("/operation/skip", SkipAsync)
            .WithName("SkipCommit")
            .WithDescription("Leaves out the commit the rebase, cherry-pick or revert stopped at and continues. Files whose uncommitted content git replaces are copied first and listed with the discards; 413 discard-too-large and 409 discard-files-changed like discard. 409 operation-moved-on, operation-damaged, binary-as-text and changes-put-aside like continue, 409 files-in-the-way, files-held, names-too-long, contents-not-downloaded, contents-damaged, filter-failed, disk-full, local-changes-in-the-way and operation-stopped like merge.");

        repo.MapPost("/operation/abort", AbortAsync)
            .WithName("AbortOperation")
            .WithDescription("Aborts the merge, rebase, cherry-pick or revert in progress. Files are copied first like skip. 409 files-in-the-way when a folder is in place of a file or the other way round, 409 files-held, names-too-long, contents-not-downloaded, contents-damaged, filter-failed and disk-full like switching, 409 no-operation when there is none, 409 operation-moved-on and binary-as-text like continue, 409 operation-damaged like continue when git could not abort or would not bring back an automatic stash, 409 changes-put-aside like merge, also when git had not started the rebase, which is over then.");

        repo.MapPost("/conflicts/take", TakeSideAsync)
            .WithName("TakeConflictSide")
            .WithDescription("Replaces conflicted files with HEAD's or the incoming version, or deletes them when that side has none; they stay conflicted until staged. The files are copied first, and backupId undoes it like a discard; 413 discard-too-large and 409 discard-files-changed like discard, 409 files-in-the-way when a folder is in place of a file, 409 files-held, names-too-long, contents-not-downloaded, contents-damaged, filter-failed and disk-full like switching. 400 for a path that is not conflicted or is a submodule.");

        repo.MapPost("/conflicts/markers", MarkersAsync)
            .WithName("GetConflictMarkers")
            .WithDescription("Which of the given conflicted paths still contain conflict markers, to ask before marking them as resolved. A POST because a list of paths can exceed the length of a URL.");

        return app;
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The commit to merge.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="options">The hook time limit.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static Task<OperationOutcome> MergeAsync(string repoId, StartOperationRequest request, RepositoryRegistry registry, RepositoryWriter writer, IOptions<GitOptions> options, CancellationToken cancellationToken) =>
        OperationService.MergeAsync(writer, registry.Get(repoId), request.Branch, request.Revision, options.Value.HookTimeout, cancellationToken);

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The commit to rebase onto.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="options">The hook time limit.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static Task<OperationOutcome> RebaseAsync(string repoId, StartOperationRequest request, RepositoryRegistry registry, RepositoryWriter writer, IOptions<GitOptions> options, CancellationToken cancellationToken) =>
        OperationService.RebaseAsync(writer, registry.Get(repoId), request.Branch, request.Revision, options.Value.HookTimeout, cancellationToken);

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="from">Full id of the oldest commit to edit.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static Task<EditableHistory> ReadHistoryAsync(string repoId, string from, RepositoryRegistry registry, CancellationToken cancellationToken) =>
        HistoryEditService.ReadAsync(registry.Get(repoId), from, cancellationToken);

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The new history.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="temp">Holds the list of steps.</param>
    /// <param name="options">The hook time limit.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static Task<OperationOutcome> EditHistoryAsync(string repoId, EditHistoryRequest request, RepositoryRegistry registry, RepositoryWriter writer, SessionTempDirectory temp, IOptions<GitOptions> options, CancellationToken cancellationToken) =>
        HistoryEditService.EditAsync(writer, temp, registry.Get(repoId), new HistoryEdit(request.Branch, request.Head, request.Steps, request.EvenIfPublished ?? false), options.Value.HookTimeout, cancellationToken);

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The commit to apply.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="options">The hook time limit.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static Task<OperationOutcome> CherryPickAsync(string repoId, StartOperationRequest request, RepositoryRegistry registry, RepositoryWriter writer, IOptions<GitOptions> options, CancellationToken cancellationToken) =>
        OperationService.CherryPickAsync(writer, registry.Get(repoId), request.Branch, request.Revision, options.Value.HookTimeout, cancellationToken);

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The commit to take back.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="options">The hook time limit.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static Task<OperationOutcome> RevertAsync(string repoId, StartOperationRequest request, RepositoryRegistry registry, RepositoryWriter writer, IOptions<GitOptions> options, CancellationToken cancellationToken) =>
        OperationService.RevertAsync(writer, registry.Get(repoId), request.Branch, request.Revision, options.Value.HookTimeout, cancellationToken);

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The operation and the commit it was shown at.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="temp">Holds the steps of a rebase when they have to change.</param>
    /// <param name="options">The hook time limit.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static Task<OperationOutcome> ContinueAsync(string repoId, OperationStepRequest request, RepositoryRegistry registry, RepositoryWriter writer, SessionTempDirectory temp, IOptions<GitOptions> options, CancellationToken cancellationToken) =>
        OperationService.ContinueAsync(writer, temp, registry.Get(repoId), new SeenOperation(request.Operation, request.StoppedAt), options.Value.HookTimeout, cancellationToken);

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The operation and the commit it was shown at.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="temp">Holds the steps of a rebase when they have to change.</param>
    /// <param name="backups">Keeps the copies.</param>
    /// <param name="options">The hook time limit.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static Task<OperationOutcome> SkipAsync(string repoId, SkipCommitRequest request, RepositoryRegistry registry, RepositoryWriter writer, SessionTempDirectory temp, DiscardBackupStore backups, IOptions<GitOptions> options, CancellationToken cancellationToken) =>
        OperationService.SkipAsync(writer, temp, backups, registry.Get(repoId), new SeenOperation(request.Operation, request.StoppedAt), request.WithoutBackup ?? false, options.Value.HookTimeout, cancellationToken);

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The operation it was shown at, and whether to do without copies.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="backups">Keeps the copies.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<NoContent> AbortAsync(string repoId, AbortOperationRequest request, RepositoryRegistry registry, RepositoryWriter writer, DiscardBackupStore backups, CancellationToken cancellationToken)
    {
        await OperationService.AbortAsync(writer, backups, registry.Get(repoId), new SeenOperation(request.Operation, request.StoppedAt), request.WithoutBackup ?? false, cancellationToken);
        return TypedResults.NoContent();
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The paths and the side.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="backups">Keeps the copies.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static Task<DiscardResult> TakeSideAsync(string repoId, TakeSideRequest request, RepositoryRegistry registry, RepositoryWriter writer, DiscardBackupStore backups, CancellationToken cancellationToken) =>
        OperationService.TakeSideAsync(writer, backups, registry.Get(repoId), request.Paths, request.Side, request.WithoutBackup ?? false, cancellationToken);

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">Conflicted paths about to be marked as resolved.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<ConflictMarkersResponse> MarkersAsync(string repoId, ConflictMarkersRequest request, RepositoryRegistry registry, CancellationToken cancellationToken) =>
        new(await OperationService.PathsWithConflictMarkersAsync(registry.Get(repoId), request.Paths, cancellationToken));
}
