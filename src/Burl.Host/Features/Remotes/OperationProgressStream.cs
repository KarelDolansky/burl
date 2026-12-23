using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Burl.Core.Remotes;
using Burl.Host.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Burl.Host.Features.Remotes;

/// <summary>The progress of an operation as server-sent events: ready, then progress until the operation ends.</summary>
internal static partial class OperationProgressStream
{
    /// <summary>First event of a progress stream: the subscription exists, so the client can start the operation.</summary>
    public const string ReadyEvent = "ready";
    public const string ProgressEvent = "progress";

    /// <param name="hub">Progress of running operations.</param>
    /// <param name="scope">What the operation belongs to, for example a repository id.</param>
    /// <param name="operationId">Id the client chose.</param>
    /// <param name="lifetime">Ends the stream when the application stops.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    /// <exception cref="ArgumentException">The id is not valid.</exception>
    public static ServerSentEventsResult<RemoteProgress?> Subscribe(
        OperationProgressHub hub,
        string scope,
        string operationId,
        IHostApplicationLifetime lifetime,
        CancellationToken cancellationToken)
    {
        Validate(operationId);
        return TypedResults.ServerSentEvents(StreamAsync(hub.Subscribe(scope, operationId), cancellationToken).EndWhenStopping(lifetime));
    }

    /// <summary>The progress sink of an operation; null when the client did not ask for progress.</summary>
    /// <exception cref="ArgumentException">The id is not valid.</exception>
    public static OperationProgressHub.Publisher? Publish(OperationProgressHub hub, string scope, string? operationId)
    {
        if (operationId is null)
        {
            return null;
        }

        Validate(operationId);
        return hub.Publish(scope, operationId);
    }

    private static void Validate(string operationId)
    {
        if (!OperationId().IsMatch(operationId))
        {
            throw new ArgumentException("An operation id has 1 to 64 letters, digits or '-'.", nameof(operationId));
        }
    }

    private static async IAsyncEnumerable<SseItem<RemoteProgress?>> StreamAsync(
        OperationProgressHub.Subscription subscription,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using (subscription)
        {
            yield return new SseItem<RemoteProgress?>(null, ReadyEvent);
            await foreach (var progress in subscription.Progress.ReadAllAsync(cancellationToken))
            {
                yield return new SseItem<RemoteProgress?>(progress, ProgressEvent);
            }
        }
    }

    [GeneratedRegex("^[A-Za-z0-9-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex OperationId();
}
