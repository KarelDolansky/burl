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

/// <summary>What every event of a repository carries.</summary>
/// <param name="ChangedMsAgo">
/// How long ago the last change happened that the event reports; before <c>ready</c>, that this client may have missed.
/// Reads that started later have seen it. An age and not a time, because the clocks of the two sides may differ.
/// </param>
/// <param name="ReportsEveryChange">Whether what was read stays true until the next event.</param>
/// <param name="Failure">Why changes are not reported live, with <c>watch-failed</c>.</param>
public sealed record RepositoryEventInfo(long ChangedMsAgo, bool ReportsEveryChange, WatchFailureInfo? Failure);

internal static class EventsEndpoints
{
    /// <summary>First event of every stream, once every later change is reported.</summary>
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

    private static ServerSentEventsResult<RepositoryEventInfo> Subscribe(
        string repoId,
        RepositoryWatchers watchers,
        IHostApplicationLifetime lifetime,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var subscription = watchers.Subscribe(repoId);
        return TypedResults.ServerSentEvents(Stream(subscription, timeProvider, cancellationToken).EndWhenStopping(lifetime));
    }

    private static async IAsyncEnumerable<SseItem<RepositoryEventInfo>> Stream(
        RepositorySubscription subscription,
        TimeProvider timeProvider,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using (subscription)
        {
            var watching = await subscription.Watching.WaitAsync(cancellationToken);
            yield return Item(Ready, watching);
            await foreach (var repositoryEvent in subscription.Events.ReadAllAsync(cancellationToken))
            {
                foreach (var name in Names(repositoryEvent))
                {
                    yield return Item(name, repositoryEvent.ChangedAt, repositoryEvent.Failure);
                }
            }
        }

        SseItem<RepositoryEventInfo> Item(string name, long changedAt, WatchFailure? failure = null) => new(
            new RepositoryEventInfo(
                (long)timeProvider.GetElapsedTime(changedAt).TotalMilliseconds,
                subscription.ReportsEveryChange,
                failure is null ? null : WatchFailureInfo.From(failure)),
            name);
    }

    private static IEnumerable<string> Names(RepositoryEvent repositoryEvent)
    {
        var reopened = repositoryEvent.Changes.HasFlag(RepositoryChanges.Reopened);
        if (reopened)
        {
            yield return RepositoryReopened;
        }

        if (repositoryEvent.Failure is not null)
        {
            yield return WatchFailed;
        }

        if (reopened)
        {
            yield break;
        }

        if (repositoryEvent.Changes.HasFlag(RepositoryChanges.Head))
        {
            yield return HeadChanged;
        }

        if (repositoryEvent.Changes.HasFlag(RepositoryChanges.Refs))
        {
            yield return RefsChanged;
        }

        if (repositoryEvent.Changes.HasFlag(RepositoryChanges.Status))
        {
            yield return StatusChanged;
        }
    }
}
