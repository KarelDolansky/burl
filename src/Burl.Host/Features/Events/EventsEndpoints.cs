using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using Burl.Core.Watching;
using Burl.Host.Features.Repositories;
using Burl.Host.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Burl.Host.Features.Events;

/// <summary>Why changes are not reported live; the commands raise a Linux inotify limit.</summary>
public sealed record WatchFailureInfo(
    WatchFailureKind Kind,
    string Message,
    string? Setting,
    long? CurrentLimit,
    long? SuggestedLimit,
    string? Command,
    string? PersistentCommand)
{
    public static WatchFailureInfo From(WatchFailure failure) => new(
        failure.Kind,
        failure.Message,
        failure.Setting,
        failure.CurrentLimit,
        failure.SuggestedLimit,
        failure.Command,
        failure.PersistentCommand);
}

internal static class EventsEndpoints
{
    /// <summary>First event of every stream: it sends the response headers, so the client knows it is subscribed.</summary>
    public const string Ready = "ready";
    public const string StatusChanged = "status-changed";
    public const string RefsChanged = "refs-changed";
    public const string HeadChanged = "head-changed";
    public const string WatchFailed = "watch-failed";

    /// <summary>The repository was opened again: its trust and everything read from it may differ.</summary>
    public const string RepositoryReopened = "repository-reopened";

    public static IEndpointRouteBuilder MapEventsEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/repos/{repoId}/events", Subscribe)
            .WithTags("Repositories")
            .WithName("GetRepositoryEvents")
            .WithSummary("Server-sent events: ready, then status-changed, refs-changed, head-changed, repository-reopened and watch-failed.")
            .WithMetadata(new WorksWithoutRepositoryAttribute());
        return app;
    }

    private static ServerSentEventsResult<WatchFailureInfo?> Subscribe(
        string repoId,
        RepositoryWatchers watchers,
        IHostApplicationLifetime lifetime,
        CancellationToken cancellationToken)
    {
        var subscription = watchers.Subscribe(repoId);
        return TypedResults.ServerSentEvents(Stream(subscription, cancellationToken).EndWhenStopping(lifetime));
    }

    private static async IAsyncEnumerable<SseItem<WatchFailureInfo?>> Stream(
        RepositorySubscription subscription,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using (subscription)
        {
            yield return new SseItem<WatchFailureInfo?>(null, Ready);
            await foreach (var repositoryEvent in subscription.Events.ReadAllAsync(cancellationToken))
            {
                foreach (var item in Items(repositoryEvent))
                {
                    yield return item;
                }
            }
        }
    }

    private static IEnumerable<SseItem<WatchFailureInfo?>> Items(RepositoryEvent repositoryEvent)
    {
        if (repositoryEvent.Failure is { } failure)
        {
            yield return new SseItem<WatchFailureInfo?>(WatchFailureInfo.From(failure), WatchFailed);
        }

        if (repositoryEvent.Changes.HasFlag(RepositoryChanges.Reopened))
        {
            yield return new SseItem<WatchFailureInfo?>(null, RepositoryReopened);
            yield break;
        }

        if (repositoryEvent.Changes.HasFlag(RepositoryChanges.Head))
        {
            yield return new SseItem<WatchFailureInfo?>(null, HeadChanged);
        }

        if (repositoryEvent.Changes.HasFlag(RepositoryChanges.Refs))
        {
            yield return new SseItem<WatchFailureInfo?>(null, RefsChanged);
        }

        if (repositoryEvent.Changes.HasFlag(RepositoryChanges.Status))
        {
            yield return new SseItem<WatchFailureInfo?>(null, StatusChanged);
        }
    }
}
