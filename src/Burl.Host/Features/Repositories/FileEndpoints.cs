using Burl.Core.Blame;
using Burl.Core.Files;
using Burl.Core.Repositories;

namespace Burl.Host.Features.Repositories;

internal static class FileEndpoints
{
    public static IEndpointRouteBuilder MapFileEndpoints(this IEndpointRouteBuilder app)
    {
        var repo = app.MapGroup("/api/repos/{repoId}").WithTags("Files");

        repo.MapGet("/tree", GetTreeAsync)
            .WithName("GetTree")
            .WithDescription("The entries of one directory at a commit, directories first, then by name; not recursive.");

        repo.MapGet("/blame", GetBlameAsync)
            .WithName("GetBlame")
            .WithDescription("Who last changed each line of a file at a commit, streamed in the order git finds the lines (not by line number). The first chunk of each commit carries its details.");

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
}
