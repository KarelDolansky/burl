using Burl.Core.History;
using Burl.Core.Refs;
using Burl.Core.Repositories;

namespace Burl.Host.Features.Repositories;

internal static class HistoryEndpoints
{
    public static IEndpointRouteBuilder MapHistoryEndpoints(this IEndpointRouteBuilder app)
    {
        var repo = app.MapGroup("/api/repos/{repoId}").WithTags("History");

        repo.MapGet("/refs", (string repoId, RepositoryRegistry registry, CancellationToken cancellationToken) =>
                RefService.ListAsync(registry.Get(repoId), cancellationToken))
            .WithName("GetRefs")
            .WithDescription("Local branches, remote-tracking branches and tags that point at commits, each sorted by name.");

        repo.MapGet("/log", GetLogAsync)
            .WithName("GetLog")
            .WithDescription("A page of history, newest first in topological order.");

        return app;
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="ref">Where the history starts: any revision; <c>HEAD</c> when absent.</param>
    /// <param name="path">Only commits that change this repository-relative path.</param>
    /// <param name="skip">Commits to skip from the start.</param>
    /// <param name="take">Most commits to return (1 to 1000, default 100).</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static Task<LogPage> GetLogAsync(
        string repoId,
        string? @ref,
        string? path,
        int? skip,
        int? take,
        RepositoryRegistry registry,
        CancellationToken cancellationToken) =>
        HistoryService.GetLogAsync(
            registry.Get(repoId),
            new LogQuery(@ref, path, skip ?? 0, take ?? LogQuery.DefaultTake),
            cancellationToken);
}
