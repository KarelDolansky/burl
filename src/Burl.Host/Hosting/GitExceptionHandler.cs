using Burl.Core.Branches;
using Burl.Core.Committing;
using Burl.Core.Content;
using Burl.Core.Files;
using Burl.Core.Git;
using Burl.Core.GitSettings;
using Burl.Core.Operations;
using Burl.Core.Parsing;
using Burl.Core.Refs;
using Burl.Core.Remotes;
using Burl.Core.Repair;
using Burl.Core.Repositories;
using Burl.Core.Ssh;
using Burl.Core.Staging;
using Burl.Core.Stashes;
using Burl.Core.Writing;
using Burl.Host.Features.GitHub;
using Burl.Host.GitHub;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Burl.Host.Hosting;

/// <summary>
/// Turns domain failures into problem details the UI can show: git errors carry the command and its stderr,
/// dubious ownership carries the <c>safe.directory</c> command for the user to run.
/// </summary>
internal sealed partial class GitExceptionHandler(IProblemDetailsService problemDetails, ILogger<GitExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var problem = exception switch
        {
            InvalidRepositoryPathException => Problem(StatusCodes.Status400BadRequest, "invalid-path", "Path not allowed", exception.Message),
            RepositoryNotFoundException => Problem(StatusCodes.Status404NotFound, "repository-not-open", "Repository not open", exception.Message),
            RevisionNotFoundException => Problem(StatusCodes.Status404NotFound, "revision-not-found", "Revision not found", exception.Message),
            PathNotFoundException => Problem(StatusCodes.Status404NotFound, "path-not-found", "Path not found", exception.Message),
            HeadDamagedException damaged => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "head-damaged", "Repository damaged", damaged.Message),
                ("repositoryPath", damaged.RepositoryPath),
                ("choices", damaged.Choices)),
            NotARepositoryException => Problem(StatusCodes.Status404NotFound, "not-a-repository", "Not a git repository", exception.Message),
            UnsupportedRepositoryException => Problem(StatusCodes.Status422UnprocessableEntity, "unsupported-repository", "Repository not supported", exception.Message),
            DubiousOwnershipException dubious => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "dubious-ownership", "Repository owned by another user", dubious.Message),
                ("repositoryPath", dubious.RepositoryPath),
                ("safeDirectoryCommand", dubious.SafeDirectoryCommand)),
            GitCommandFailedException failed when failed.StandardError.Contains("not a git repository", StringComparison.Ordinal) => WithExtensions(
                Problem(StatusCodes.Status404NotFound, "not-a-repository", "Not a git repository", NotRecognized),
                ("standardError", failed.StandardError)),
            GitCommandFailedException failed when IndexDamagedException.IsReported(failed.StandardError) => WithExtensions(
                IndexDamaged(new IndexDamagedException(failed)),
                ("standardError", failed.StandardError)),
            IndexDamagedException index => IndexDamaged(index),
            GitCommandFailedException failed => WithExtensions(
                Problem(StatusCodes.Status500InternalServerError, "git-command-failed", "git command failed", failed.Message),
                ("command", failed.Command),
                ("exitCode", failed.ExitCode),
                ("standardError", failed.StandardError),
                ("isDamaged", DamagedObjectsException.IsReported(failed.StandardError))),
            FileChangedOnDiskException changed => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "file-changed-on-disk", "File changed on disk", changed.Message),
                ("currentHash", changed.CurrentHash)),
            UnrepresentableCharactersException unrepresentable => WithExtensions(
                Problem(StatusCodes.Status422UnprocessableEntity, "unrepresentable-characters", "Characters not representable", unrepresentable.Message),
                ("encoding", unrepresentable.Encoding),
                ("characters", unrepresentable.Characters)),
            LossyEncodingException => Problem(StatusCodes.Status422UnprocessableEntity, "lossy-encoding", "Encoding does not fit the file", exception.Message),
            ReadOnlyFileException => Problem(StatusCodes.Status422UnprocessableEntity, "file-read-only", "File is read-only", exception.Message),
            RemoteRepositoryReadOnlyException => Problem(StatusCodes.Status409Conflict, "remote-read-only", "Remote repository is read-only", exception.Message),
            NotOnThisComputerException => Problem(StatusCodes.Status409Conflict, "not-on-this-computer", "Files are on the server", exception.Message),
            SshConnectionException ssh => WithExtensions(
                Problem(StatusCodes.Status502BadGateway, "ssh-failed", "SSH connection failed", ssh.Message),
                ("failure", ssh.Failure.ToString()),
                ("host", ssh.Destination.Host)),
            WritesNotAllowedException notAllowed => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "writes-not-allowed", "Repository not trusted to be changed", notAllowed.Message),
                ("commandSettings", notAllowed.Assessment.CommandSettings),
                ("writeCommandSettings", notAllowed.Assessment.WriteCommandSettings)),
            CommitRefusedException refused => WithExtensions(
                Problem(StatusCodes.Status422UnprocessableEntity, "commit-refused", "Not committed", WithAdvice(refused.Message, refused.Output)),
                ("output", refused.Output)),
            HeadMovedException => Problem(StatusCodes.Status409Conflict, "head-moved", "The branch has moved", exception.Message),
            EarlierCommitsMissingException => Problem(StatusCodes.Status409Conflict, "commits-not-downloaded", "Earlier commits are not here", exception.Message),
            CommitNotUndoableException => Problem(StatusCodes.Status422UnprocessableEntity, "commit-not-undoable", "Commit cannot be undone", exception.Message),
            HistoryNotEditableException => Problem(StatusCodes.Status422UnprocessableEntity, "history-not-editable", "Commits cannot be edited", exception.Message),
            CommitPublishedException published => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "commit-published", published.IsUnreadable ? "Commit may already be pushed" : "Commit already pushed", published.Message),
                ("remoteBranch", published.RemoteBranch),
                ("isUnreadable", published.IsUnreadable)),
            DiffChangedException => Problem(StatusCodes.Status409Conflict, "diff-changed", "The diff changed", exception.Message),
            LinesNotAppliedException notApplied => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "lines-not-applied", "Lines not staged", notApplied.Message),
                ("standardError", notApplied.StandardError)),
            GitRefusedException refused => WithExtensions(Refused(refused.Output), ("output", refused.Output)),
            FilesHeldException held => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "files-held", "Files in use", held.Message),
                ("paths", held.Paths)),
            NamesTooLongException tooLong => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "names-too-long", "Name too long", tooLong.Message),
                ("paths", tooLong.Paths)),
            BinaryAsTextException binary => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "binary-as-text", TitleOf(binary.Damage), binary.Message),
                ("paths", binary.Paths)),
            AlwaysChangedException always => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "always-changed", always.IsStashKept ? "Stash not applied" : "Changes would not come back", always.Message),
                ("paths", always.Paths)),
            RenamedInCaseException renamed => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "renamed-in-case", renamed.IsStashKept ? "Stash not applied" : "Changes would not come back", renamed.Message),
                ("paths", renamed.Paths)),
            FilteredAwayException filtered => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "filtered-away", "Files would not come back whole", filtered.Message),
                ("paths", filtered.Paths)),
            StagedOtherwiseException otherwise => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "staged-otherwise", otherwise.LeftOut.Paths.Count > 0 ? "Not everything staged" : "Staged, but not as in the folder", otherwise.Message),
                ("paths", otherwise.Converted.Concat(otherwise.Links).Concat(otherwise.LeftOut.Paths))),
            ContentsNotDownloadedException notDownloaded => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "contents-not-downloaded", "Files not downloaded", notDownloaded.Message),
                ("output", notDownloaded.Output)),
            DamagedContentsException damaged => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "contents-damaged", "Repository damaged", damaged.Message),
                ("paths", damaged.Paths)),
            DamagedObjectsException objects => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "objects-damaged", "Repository damaged", objects.Message),
                ("paths", objects.Paths)),
            HeadUnreadableException unreadable => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "head-unreadable", "Last commit not readable", unreadable.Message),
                ("branch", unreadable.Branch),
                ("stored", unreadable.Stored)),
            DamagedFilesNotCopiedException => Problem(StatusCodes.Status409Conflict, "damaged-files-not-copied", "Nothing repaired", exception.Message),
            RepairOutdatedException => Problem(StatusCodes.Status409Conflict, "repair-outdated", "Something else is damaged now", exception.Message),
            RepairNotFoundException => Problem(StatusCodes.Status404NotFound, "repair-not-found", "Nothing to undo", exception.Message),
            RepairUndoConflictException => Problem(StatusCodes.Status409Conflict, "repair-undo-conflict", "Repository used since", exception.Message),
            SettingNotChangedException => Problem(StatusCodes.Status409Conflict, "git-setting-not-changed", "Setting not changed", exception.Message),
            SettingsNotPutBackException => Problem(StatusCodes.Status409Conflict, "git-setting-not-checked", "Changed, but not checked", exception.Message),
            SettingsUndoException => Problem(StatusCodes.Status409Conflict, "git-settings-not-undone", "Change not undone", exception.Message),
            RefsDamagedException refs => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "refs-damaged", "Branches lost", refs.Message),
                ("output", string.Join('\n', refs.Lines))),
            ConfigDamagedException config => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "config-damaged", "Settings of the repository lost", config.Message),
                ("output", string.Join('\n', config.Commands))),
            OperationDamagedException damaged => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "operation-damaged", "Repository damaged", damaged.Message),
                ("paths", new[] { damaged.File })),
            FilterFailedException filterFailed => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "filter-failed", "Files not ready", filterFailed.Message),
                ("output", filterFailed.Output)),
            DiskFullException full => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "disk-full", "Not enough disk space", full.Message),
                ("neededBytes", full.NeededBytes),
                ("freeBytes", full.FreeBytes)),
            FilesNotWrittenException notWritten => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "files-not-written", notWritten.IsDone ? "Done, but not all files were written" : "Stopped part way", notWritten.Message),
                ("output", notWritten.Output)),
            ChangesPutAsideException putAside => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "changes-put-aside", putAside.Place == StashPlace.List ? "Your changes are in a stash" : "Your changes were put aside", putAside.Message),
                ("commit", putAside.Commit),
                ("output", putAside.Output)),
            DiscardHookFailedException hookFailed => WithExtensions(
                HookFailed(hookFailed),
                ("output", hookFailed.Output),
                ("discarded", hookFailed.Result)),
            CheckoutHookFailedException hookFailed => WithExtensions(HookFailed(hookFailed), ("output", hookFailed.Output)),
            DirectoryNotUsableException => Problem(StatusCodes.Status409Conflict, "directory-not-usable", "Folder not usable", exception.Message),
            CloneNotCheckedOutException notCheckedOut => WithExtensions(
                Problem(StatusCodes.Status422UnprocessableEntity, "clone-not-checked-out", "Cloned, but not all files were written", notCheckedOut.Message),
                ("output", notCheckedOut.Output)),
            NamesCollideException collide => WithExtensions(
                Problem(StatusCodes.Status422UnprocessableEntity, "names-collide", "Cloned, but some names are the same here", collide.Message),
                ("paths", collide.Paths)),
            RepositoryNotCreatedException notCreated => WithExtensions(
                Problem(StatusCodes.Status422UnprocessableEntity, "repository-not-created", "Repository not created", RemoteConnection.HasFailed(notCreated.Output) ? RemoteConnection.Advice : notCreated.Message),
                ("output", notCreated.Output)),
            RefNameCollidesException => Problem(StatusCodes.Status409Conflict, "name-collides", "Name not usable on this disk", exception.Message),
            RefFileSharedException => Problem(StatusCodes.Status409Conflict, "names-shared", "Names that this disk mixes up", exception.Message),
            RemoteNamesCollideException remote => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "remote-names-collide", "Names that this disk mixes up", remote.Message),
                ("output", remote.Output)),
            CommitsLeftBehindException left => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "commits-left-behind", "Commits without a branch", left.Message),
                ("commit", left.Commit),
                ("count", left.Count)),
            BranchNotMergedException notMerged => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "branch-not-merged", "Branch not merged", notMerged.Message),
                ("branch", notMerged.Branch),
                ("commit", notMerged.Commit),
                ("output", notMerged.Output)),
            BranchMovedException moved => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "branch-moved", "Branch moved", moved.Message),
                ("branch", moved.Branch)),
            TagMovedException => Problem(StatusCodes.Status409Conflict, "tag-moved", "Tag moved", exception.Message),
            IdentityMissingException => Problem(StatusCodes.Status409Conflict, "identity-missing", "Name and e-mail not set", exception.Message),
            OperationInProgressException inProgress => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "operation-in-progress", "Another operation in progress", inProgress.Message),
                ("operation", inProgress.Running.ToString())),
            OperationStoppedException stopped => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "operation-stopped", "Stopped without a conflict", WithAdvice(stopped.Message, stopped.Output)),
                ("operation", stopped.Operation.ToString()),
                ("output", stopped.Output)),
            RevertNotCommittedException staged => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "revert-not-committed", "Revert not committed", WithAdvice(staged.Message, staged.Output)),
                ("output", staged.Output)),
            NoOperationInProgressException => Problem(StatusCodes.Status409Conflict, "no-operation", "No such operation in progress", exception.Message),
            OperationMovedOnException => Problem(StatusCodes.Status409Conflict, "operation-moved-on", "The operation in progress has changed", exception.Message),
            CommitPendingException => Problem(StatusCodes.Status409Conflict, "commit-pending", "Commit not made yet", exception.Message),
            NothingToApplyException => Problem(StatusCodes.Status409Conflict, "nothing-to-apply", "Nothing to apply", exception.Message),
            ConflictsUnresolvedException unresolved => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "conflicts-unresolved", "Conflicts not resolved", unresolved.Message),
                ("paths", unresolved.Paths)),
            StashNotFoundException => Problem(StatusCodes.Status404NotFound, "stash-not-found", "Stash not found", exception.Message),
            StashNotDroppedException => Problem(StatusCodes.Status409Conflict, "stash-not-dropped", "Stash not deleted", exception.Message),
            PathNotStashableException => Problem(StatusCodes.Status409Conflict, "path-not-stashable", "File not stashed", exception.Message),
            StashIncompleteException incomplete => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "stash-incomplete", "Stashed, but not everything was cleaned up", incomplete.Message),
                ("output", incomplete.Output)),
            OperationNotStashableException notStashable => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "operation-not-stashable", "Changes not stashed", notStashable.Message),
                ("operation", notStashable.Running.ToString())),
            FilesInTheWayException inTheWay => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "files-in-the-way", inTheWay.Kind == InTheWay.NotTracked ? "Files would be overwritten" : "Staged changes would be lost", inTheWay.Message),
                ("paths", inTheWay.Paths)),
            LocalChangesInTheWayException changes => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "local-changes-in-the-way", "Changes not committed", changes.Message),
                ("paths", changes.Paths)),
            MarkedFilesChangedException marked => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "marked-files-changed", "Changes would be lost", marked.Message),
                ("paths", marked.Paths)),
            MarkedFilesResetException => Problem(StatusCodes.Status409Conflict, "marked-files-reset", "Changes not put back", exception.Message),
            StashFilesInTheWayException inTheWay => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "stash-files-in-the-way", "Stash not applied", inTheWay.Message),
                ("paths", inTheWay.Paths)),
            StashIndexConflictException indexConflict => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "stash-index-conflict", "Staged changes not restorable", indexConflict.Message),
                ("output", indexConflict.Output)),
            RemoteAuthenticationFailedException authentication => WithExtensions(
                Problem(StatusCodes.Status422UnprocessableEntity, "remote-authentication-failed", authentication.IsHostKeyUnknown ? "Server not known" : "Remote refused the credentials", authentication.Message),
                ("output", authentication.Output)),
            BranchChangedException => Problem(StatusCodes.Status409Conflict, "branch-changed", "Another branch is checked out", exception.Message),
            NoCurrentBranchException => Problem(StatusCodes.Status409Conflict, "no-current-branch", "Not on a branch", exception.Message),
            UpstreamMissingException upstream => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "upstream-missing", "No upstream", upstream.Message),
                ("branch", upstream.Branch),
                ("upstream", upstream.Upstream)),
            PullNotFastForwardException notFastForward => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "pull-not-fast-forward", "Branches have diverged", notFastForward.Message),
                ("branch", notFastForward.Branch),
                ("output", notFastForward.Output)),
            FetchOverwritesBranchesException => Problem(StatusCodes.Status409Conflict, "fetch-overwrites-branches", "Fetch would touch your branches", exception.Message),
            PushRejectedException rejected => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "push-rejected", "Push rejected", rejected.Message),
                ("branch", rejected.Branch),
                ("reason", Kebab(rejected.Reason)),
                ("output", rejected.Output),
                ("replaced", rejected.Replaced)),
            RepositoryLockedException => Problem(StatusCodes.Status409Conflict, "repository-locked", "Repository locked by another git process", exception.Message),
            DiscardBackupNotFoundException => Problem(StatusCodes.Status404NotFound, "discard-not-found", "Nothing to undo", exception.Message),
            DiscardUndoConflictException conflict => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "discard-undo-conflict", "Files changed since", conflict.Message),
                ("paths", conflict.Paths)),
            DiscardFilesChangedException changed => WithExtensions(
                Problem(StatusCodes.Status409Conflict, "discard-files-changed", "Files changed at the same moment", changed.Message),
                ("paths", changed.Paths)),
            DiscardBackupTooLargeException tooLarge => WithExtensions(
                Problem(StatusCodes.Status413PayloadTooLarge, "discard-too-large", "Too large to keep a copy", tooLarge.Message),
                ("totalBytes", tooLarge.TotalBytes),
                ("maxBytes", tooLarge.MaxBytes)),
            GitStoppedException => Problem(StatusCodes.Status422UnprocessableEntity, "git-stopped", "git was stopped", exception.Message),
            GitTimeoutException => Problem(StatusCodes.Status504GatewayTimeout, "git-timeout", "git did not finish in time", exception.Message),
            GitUnavailableException => Problem(StatusCodes.Status503ServiceUnavailable, "git-unavailable", "git is not available", exception.Message),
            GitObjectTooLargeException => Problem(StatusCodes.Status413PayloadTooLarge, "object-too-large", "Object too large", exception.Message),
            GitOutputException => Problem(StatusCodes.Status500InternalServerError, "git-output", "Unexpected git output", exception.Message),
            NoGitHubRepositoryException => Problem(StatusCodes.Status404NotFound, "no-github-repository", "Not on GitHub", exception.Message),
            GitHubNotSignedInException => Problem(StatusCodes.Status409Conflict, "github-not-signed-in", "Not signed in to GitHub", exception.Message),
            GitHubRepositoryNotAccessibleException => Problem(StatusCodes.Status404NotFound, "github-repository-not-accessible", "Repository not visible on GitHub", exception.Message),
            GitHubIssueNotFoundException => Problem(StatusCodes.Status404NotFound, "github-issue-not-found", "Issue not found", exception.Message),
            GitHubRateLimitedException limited => WithExtensions(
                Problem(StatusCodes.Status429TooManyRequests, "github-rate-limited", "GitHub rate limit reached", limited.Message),
                ("until", limited.Until)),
            GitHubUnreachableException => Problem(StatusCodes.Status502BadGateway, "github-unreachable", "GitHub unreachable", exception.Message),
            GitHubQueryException => Problem(StatusCodes.Status502BadGateway, "github-query-failed", "GitHub query failed", exception.Message),
            ArgumentException argument => Problem(StatusCodes.Status400BadRequest, "invalid-argument", "Invalid request", argument.Explanation()),
            UnauthorizedAccessException => Problem(StatusCodes.Status403Forbidden, "access-denied", "Access denied", exception.Message),
            DriveNotRespondingException => Problem(StatusCodes.Status503ServiceUnavailable, "drive-not-responding", "Drive not responding", exception.Message),
            IOException and not BadHttpRequestException =>
                Problem(StatusCodes.Status500InternalServerError, "file-access-failed", "File not accessible", exception.Message),
            _ => null,
        };

        if (problem is null)
        {
            return false;
        }

        if (problem.Status >= StatusCodes.Status500InternalServerError)
        {
            LogGitFailure(logger, exception);
        }

        httpContext.Response.StatusCode = problem.Status!.Value;
        // A client that takes no JSON, such as an event stream, gets the status alone.
        await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problem,
            Exception = exception,
        });
        return true;
    }

    private const string NotRecognized = "git does not recognize the repository any more. Its git directory is damaged, or something is deleting or moving it.";

    private static ProblemDetails IndexDamaged(IndexDamagedException exception) =>
        Problem(StatusCodes.Status409Conflict, "index-damaged", "Repository damaged", exception.Message);

    private static ProblemDetails Refused(string output)
    {
        var (title, detail) = output switch
        {
            _ when RemoteConnection.HasFailed(output) => ("Remote not reachable", RemoteConnection.Advice),
            _ when SigningFailure.IsIn(output) => ("git refused the change", SigningFailure.Advice),
            "" => ("git refused the change", "git did not say why."),
            _ => ("git refused the change", output),
        };
        return Problem(StatusCodes.Status422UnprocessableEntity, "git-refused", title, detail);
    }

    private static string WithAdvice(string message, string output) =>
        SigningFailure.IsIn(output) ? $"{message} {SigningFailure.Advice}" : message;

    private static string TitleOf(BinaryDamage damage) => damage switch
    {
        BinaryDamage.StashApplied => "Applied, but the stash is kept",
        BinaryDamage.BroughtBack => "Files damaged, but a stash has them",
        _ => "Files would be damaged",
    };

    private static ProblemDetails HookFailed(CheckoutHookFailedException failure) =>
        Problem(StatusCodes.Status422UnprocessableEntity, "checkout-hook-failed", "Done, but a hook failed", failure.Message);

    private static string Kebab(PushRejection reason) => reason switch
    {
        PushRejection.FetchFirst => "fetch-first",
        PushRejection.NonFastForward => "non-fast-forward",
        PushRejection.StaleInfo => "stale-info",
        PushRejection.NotIntegrated => "not-integrated",
        PushRejection.RemoteRejected => "remote-rejected",
        _ => "other",
    };

    private static ProblemDetails Problem(int status, string type, string title, string detail) => new()
    {
        Status = status,
        Type = ProblemTypes.Base + type,
        Title = title,
        Detail = detail,
    };

    private static ProblemDetails WithExtensions(ProblemDetails problem, params (string Key, object? Value)[] extensions)
    {
        foreach (var (key, value) in extensions)
        {
            problem.Extensions[key] = value;
        }

        return problem;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "git failure")]
    private static partial void LogGitFailure(ILogger logger, Exception exception);
}
