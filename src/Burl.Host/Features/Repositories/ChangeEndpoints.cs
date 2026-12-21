using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Writing;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Burl.Host.Features.Repositories;

/// <summary>Write operations on the working tree and the index.</summary>
internal static class ChangeEndpoints
{
    public static IEndpointRouteBuilder MapChangeEndpoints(this IEndpointRouteBuilder app)
    {
        var repo = app.MapGroup("/api/repos/{repoId}").WithTags("Changes");

        repo.MapPost("/stage", StageAsync)
            .WithName("StagePaths")
            .WithDescription("Stages files or directories as they are in the working tree (git add --all), deletions included. 409 when the repository is not trusted to be changed or another git process holds its index.");

        repo.MapPost("/unstage", UnstageAsync)
            .WithName("UnstagePaths")
            .WithDescription("Puts the index entries of files or directories back to HEAD (git reset -- paths); HEAD and the working tree stay.");

        repo.MapPost("/discard", DiscardAsync)
            .WithName("DiscardChanges")
            .WithDescription("Discards unstaged changes: tracked files go back to their index version, untracked files are deleted; ignored files, staged changes and submodules stay. The files are copied first, so the discard can be undone; 413 when they are too large to copy, unless withoutBackup is set. 400 for a conflicted path or a nested repository.");

        repo.MapPost("/discard/{backupId}/undo", UndoDiscardAsync)
            .WithName("UndoDiscard")
            .WithDescription("Puts the files of a discard back. 409 when one of them changed since (nothing is put back), 404 when the discard is unknown, expired or already undone.");

        return app;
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
