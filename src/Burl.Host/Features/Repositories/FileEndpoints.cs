using Burl.Core.Blame;
using Burl.Core.Files;
using Burl.Core.History;
using Burl.Core.Repositories;

namespace Burl.Host.Features.Repositories;

internal static class FileEndpoints
{
    public static IEndpointRouteBuilder MapFileEndpoints(this IEndpointRouteBuilder app)
    {
        var repo = app.MapGroup("/api/repos/{repoId}").WithTags("Files");

        repo.MapGet("/tree", GetTreeAsync)
            .WithName("GetTree")
            .WithDescription("The entries of one directory at a commit, directories first, then by name; not recursive. Without a revision they are those of HEAD, and 409 head-unreadable like the status.");

        repo.MapGet("/blame", GetBlameAsync)
            .WithName("GetBlame")
            .WithDescription("Who last changed each line of a file at a commit, streamed in the order git finds the lines (not by line number). The first chunk of each commit carries its details.");

        repo.MapGet("/file-history", GetFileHistoryAsync)
            .WithName("GetFileHistory")
            .WithDescription("A page of the commits that changed a file, newest first, following renames, streamed while git finds them. Fewer commits than asked for mean the end of the history. Merge commits are not listed, as with git log --follow.");

        repo.MapGet("/line-history", GetLineHistoryAsync)
            .WithName("GetLineHistory")
            .WithDescription("A page of the commits that changed a range of lines of a file, newest first, as git log -L tracks the range back through edits and renames.");

        repo.MapGet("/line-history/diff", GetLineDiffAsync)
            .WithName("GetLineDiff")
            .WithDescription("How one commit of a line history changed the range: the hunks git log -L prints for it.");

        return app;
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="rev">Any revision; HEAD when absent.</param>
    /// <param name="path">Repository-relative directory; the top when absent.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static Task<TreeListing> GetTreeAsync(
        string repoId,
        string? rev,
        string? path,
        RepositoryRegistry registry,
        CancellationToken cancellationToken) =>
        TreeService.ListAsync(registry.Get(repoId), rev, path, cancellationToken);

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="rev">Any revision.</param>
    /// <param name="path">Repository-relative path of a file at that revision.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<IAsyncEnumerable<BlameChunk>> GetBlameAsync(
        string repoId,
        string rev,
        string path,
        RepositoryRegistry registry,
        CancellationToken cancellationToken)
    {
        var repository = registry.Get(repoId);
        var commit = await BlameService.ResolveAsync(repository, rev, path, cancellationToken);
        return BlameService.StreamAsync(repository, commit, path, cancellationToken);
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="rev">Any revision; the history starts there.</param>
    /// <param name="path">Repository-relative path of a file at that revision.</param>
    /// <param name="skip">Commits to skip from the start.</param>
    /// <param name="take">Most commits to return (1 to 1000, default 100).</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static async Task<IAsyncEnumerable<FileRevision>> GetFileHistoryAsync(
        string repoId,
        string rev,
        string path,
        int? skip,
        int? take,
        RepositoryRegistry registry,
        CancellationToken cancellationToken)
    {
        var repository = registry.Get(repoId);
        var file = await TreeService.ResolveFileOrSubmoduleAsync(repository, rev, path, cancellationToken);
        return FileHistoryService.StreamFileHistoryAsync(repository, file, skip ?? 0, take ?? LogQuery.DefaultTake, cancellationToken);
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="rev">Any revision; the lines are those of the file there.</param>
    /// <param name="path">Repository-relative path of a file at that revision.</param>
    /// <param name="start">First line, from 1.</param>
    /// <param name="end">Last line, at least start; clamped to the end of the file.</param>
    /// <param name="skip">Commits to skip from the start.</param>
    /// <param name="take">Most commits to return (1 to 1000, default 100).</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static Task<LineHistoryPage> GetLineHistoryAsync(
        string repoId,
        string rev,
        string path,
        int start,
        int end,
        int? skip,
        int? take,
        RepositoryRegistry registry,
        CancellationToken cancellationToken) =>
        FileHistoryService.GetLineHistoryAsync(registry.Get(repoId), rev, path, start, end, skip ?? 0, take ?? LogQuery.DefaultTake, cancellationToken);

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="rev">The revision of the line history.</param>
    /// <param name="path">Repository-relative path of a file at that revision.</param>
    /// <param name="start">First line of the range, as for the line history.</param>
    /// <param name="end">Last line of the range.</param>
    /// <param name="commit">Full id of a commit of the line history.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static Task<LineRangeDiff> GetLineDiffAsync(
        string repoId,
        string rev,
        string path,
        int start,
        int end,
        string commit,
        RepositoryRegistry registry,
        CancellationToken cancellationToken) =>
        FileHistoryService.GetLineDiffAsync(registry.Get(repoId), rev, path, start, end, commit, cancellationToken);
}
