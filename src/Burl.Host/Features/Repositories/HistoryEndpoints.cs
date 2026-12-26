using Burl.Core.History;
using Burl.Core.Refs;
using Burl.Core.Repositories;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Burl.Host.Features.Repositories;

internal static class HistoryEndpoints
{
    public static IEndpointRouteBuilder MapHistoryEndpoints(this IEndpointRouteBuilder app)
    {
        var repo = app.MapGroup("/api/repos/{repoId}").WithTags("History");

        repo.MapGet("/refs", (string repoId, RepositoryRegistry registry, CancellationToken cancellationToken) =>
                RefService.ListAsync(registry.Get(repoId), cancellationToken))
            .WithName("GetRefs")
            .WithDescription("Local branches (with the name of their upstream), remote-tracking branches and tags that point at commits, each sorted by name, and the refs git cannot read. 409 refs-damaged, as from every write, when a power failure has damaged the file with many refs and git takes them for deleted; output has the commands or the lines that bring them back.");

        repo.MapPost("/refs/tracking", (string repoId, UpstreamTrackingRequest request, RepositoryRegistry registry, CancellationToken cancellationToken) =>
                UpstreamTrackingService.GetAsync(registry.Get(repoId), request.Refs, cancellationToken))
            .WithName("GetUpstreamTracking")
            .WithDescription($"Ahead/behind against their upstream of the local branches named by `refs` (full names, at most {UpstreamTrackingService.MaxBranches}); branches without an upstream are left out. A POST because a list of names can exceed the length of a URL.");

        repo.MapGet("/log", GetLogAsync)
            .WithName("GetLog")
            .WithDescription("A page of history, newest first in topological order, with its graph rows unless author, date or text filters are set. Filters combine with AND, several values of one filter with OR.");

        repo.MapGet("/commit/{**revision}", (string repoId, string revision, RepositoryRegistry registry, CancellationToken cancellationToken) =>
                CommitService.GetAsync(registry.Get(repoId), revision, cancellationToken))
            .WithName("GetCommit")
            .WithDescription("One commit: message, author, committer, signature and the files it changed compared with its first parent.");

        repo.MapGet("/authors", (string repoId, RepositoryRegistry registry, CancellationToken cancellationToken) =>
                AuthorService.ListAsync(registry.Get(repoId), cancellationToken))
            .WithName("GetAuthors")
            .WithDescription("Authors of the commits on all refs, most commits first, and the configured user.email.");

        return app;
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="all">Also start from every branch, remote-tracking branch, tag and HEAD.</param>
    /// <param name="since">Only commits committed at or after this time.</param>
    /// <param name="until">Only commits committed at or before this time.</param>
    /// <param name="text">Only commits whose message, id, author name or e-mail contains this text.</param>
    /// <param name="regex">The text is a regular expression.</param>
    /// <param name="matchCase">The text matches only in the same case.</param>
    /// <param name="skip">Matching commits to skip from the start.</param>
    /// <param name="take">Most commits to return (1 to 1000, default 100).</param>
    /// <param name="lanes">Lanes the graph is drawn with; lines beyond them are left out. Every lane when absent.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="options">History settings.</param>
    /// <param name="cache">Graph state and commits read ahead between pages.</param>
    /// <param name="ref">Where the history starts: revisions, <c>^rev</c> exclusions and <c>a..b</c> / <c>a...b</c> ranges; <c>HEAD</c> when absent.</param>
    /// <param name="path">Only commits that change one of these repository-relative paths.</param>
    /// <param name="author">Only commits by one of these authors: an e-mail, or <c>name &lt;&gt;</c> for an author without one.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static Task<LogPage> GetLogAsync(
        string repoId,
        bool? all,
        DateTimeOffset? since,
        DateTimeOffset? until,
        string? text,
        bool? regex,
        bool? matchCase,
        int? skip,
        int? take,
        int? lanes,
        RepositoryRegistry registry,
        IOptions<HistoryOptions> options,
        HistoryCache cache,
        [FromQuery] string[]? @ref = null,
        [FromQuery] string[]? path = null,
        [FromQuery] string[]? author = null,
        CancellationToken cancellationToken = default) =>
        HistoryService.GetLogAsync(
            registry.Get(repoId),
            new LogQuery
            {
                Revisions = @ref ?? [],
                AllRefs = all ?? false,
                Paths = path ?? [],
                Authors = author ?? [],
                Since = since,
                Until = until,
                Text = string.IsNullOrEmpty(text) ? null : new TextFilter(text, regex ?? false, matchCase ?? false),
                Skip = skip ?? 0,
                Take = take ?? LogQuery.DefaultTake,
                Lanes = lanes,
            },
            options.Value,
            cache,
            cancellationToken);
}

/// <param name="Refs">Full names of local branches (<c>refs/heads/…</c>).</param>
public sealed record UpstreamTrackingRequest(IReadOnlyList<string> Refs);
