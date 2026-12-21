using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Burl.Core.Git;
using Burl.Core.Remotes;
using Burl.Core.Repositories;
using Burl.Core.Writing;
using Burl.Host.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace Burl.Host.Features.Remotes;

/// <param name="Remote">A configured remote; omit to fetch all of them.</param>
/// <param name="OperationId">Id the client subscribed to for progress (letters, digits and '-', at most 64).</param>
public sealed record FetchRequest(string? Remote, string? OperationId);

/// <param name="Mode">Default follows pull.rebase/pull.ff and otherwise only fast-forwards.</param>
/// <param name="OperationId">Id the client subscribed to for progress.</param>
public sealed record PullRequest(PullMode? Mode, string? OperationId);

/// <param name="Remote">Remote for a branch without an upstream of the same name; it becomes the upstream. Omit to push to the upstream.</param>
/// <param name="ForceWithLease">Replace the remote branch if it is still where this repository last fetched it and that commit is part of the branch.</param>
/// <param name="OperationId">Id the client subscribed to for progress.</param>
public sealed record PushRequest(string? Remote, bool? ForceWithLease, string? OperationId);

/// <param name="StoppedIn">The merge or rebase that stopped with conflicts; null when the pull completed.</param>
public sealed record PullResponse(OperationInProgress? StoppedIn);

/// <summary>Fetch, pull and push with progress as server-sent events.</summary>
internal static partial class RemoteEndpoints
{
    /// <summary>First event of a progress stream: the subscription exists, so the client can start the operation.</summary>
    public const string ReadyEvent = "ready";
    public const string ProgressEvent = "progress";

    public static IEndpointRouteBuilder MapRemoteEndpoints(this IEndpointRouteBuilder app)
    {
        var repo = app.MapGroup("/api/repos/{repoId}").WithTags("Remotes");

        repo.MapGet("/remotes", ListAsync)
            .WithName("ListRemotes")
            .WithDescription("The configured remotes; HTTP(S) URLs without user names or tokens.");

        repo.MapGet("/operations/{operationId}/progress", SubscribeProgress)
            .WithName("GetOperationProgress")
            .WithSummary("Server-sent events: ready, then progress (git's latest progress line and percentage) until the operation with this id ends.");

        repo.MapPost("/fetch", FetchAsync)
            .WithName("Fetch")
            .WithDescription("Fetches one remote or all, as configured. 422 remote-authentication-failed when credentials are missing or refused; 422 git-refused with git's output for other failures.");

        repo.MapPost("/pull", PullAsync)
            .WithName("Pull")
            .WithDescription("Pulls the upstream into the current branch. 409 no-current-branch, upstream-missing, or pull-not-fast-forward (choose merge or rebase); conflicts return stoppedIn.");

        repo.MapPost("/push", PushAsync)
            .WithName("Push")
            .WithDescription("Pushes the current branch to its upstream of the same name, or to the given remote and tracks it. 409 upstream-missing or push-rejected with the reason.");

        return app;
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static Task<IReadOnlyList<RemoteInfo>> ListAsync(string repoId, RepositoryRegistry registry, CancellationToken cancellationToken)
    {
        var repository = registry.Get(repoId);
        return RemoteService.ListAsync(repository.Runner, repository.CommandDirectory, cancellationToken);
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="operationId">The id the client will send with the request.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="hub">Progress of running operations.</param>
    /// <param name="lifetime">Ends the stream when Burl stops.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static ServerSentEventsResult<RemoteProgress?> SubscribeProgress(
        string repoId,
        string operationId,
        RepositoryRegistry registry,
        OperationProgressHub hub,
        IHostApplicationLifetime lifetime,
        CancellationToken cancellationToken)
    {
        registry.Get(repoId);
        ValidateOperationId(operationId);
        return TypedResults.ServerSentEvents(StreamAsync(hub.Subscribe(repoId, operationId), cancellationToken).EndWhenStopping(lifetime));
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">The remote.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="hub">Progress of running operations.</param>
    /// <param name="options">The network time limit.</param>
    /// <param name="cancellationToken">Request aborted; stops git.</param>
    private static async Task<NoContent> FetchAsync(
        string repoId,
        FetchRequest request,
        RepositoryRegistry registry,
        RepositoryWriter writer,
        OperationProgressHub hub,
        IOptions<GitOptions> options,
        CancellationToken cancellationToken)
    {
        var repository = registry.Get(repoId);
        using var progress = Publisher(hub, repoId, request.OperationId);
        await RemoteService.FetchAsync(writer, repository, request.Remote, progress, options.Value.NetworkTimeout, cancellationToken);
        return TypedResults.NoContent();
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">How to combine the commits.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="hub">Progress of running operations.</param>
    /// <param name="options">The network time limit.</param>
    /// <param name="cancellationToken">Request aborted; stops git.</param>
    private static async Task<PullResponse> PullAsync(
        string repoId,
        PullRequest request,
        RepositoryRegistry registry,
        RepositoryWriter writer,
        OperationProgressHub hub,
        IOptions<GitOptions> options,
        CancellationToken cancellationToken)
    {
        var repository = registry.Get(repoId);
        using var progress = Publisher(hub, repoId, request.OperationId);
        var result = await RemoteService.PullAsync(writer, repository, request.Mode ?? PullMode.Default, progress, options.Value.NetworkTimeout, cancellationToken);
        return new PullResponse(result.StoppedIn);
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">Where to push and whether to replace the remote branch.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="hub">Progress of running operations.</param>
    /// <param name="options">The network time limit.</param>
    /// <param name="cancellationToken">Request aborted; stops git.</param>
    private static async Task<PushResult> PushAsync(
        string repoId,
        PushRequest request,
        RepositoryRegistry registry,
        RepositoryWriter writer,
        OperationProgressHub hub,
        IOptions<GitOptions> options,
        CancellationToken cancellationToken)
    {
        var repository = registry.Get(repoId);
        using var progress = Publisher(hub, repoId, request.OperationId);
        return await RemoteService.PushAsync(
            writer, repository, request.Remote, request.ForceWithLease ?? false, progress, options.Value.NetworkTimeout, cancellationToken);
    }

    private static OperationProgressHub.Publisher? Publisher(OperationProgressHub hub, string repoId, string? operationId)
    {
        if (operationId is null)
        {
            return null;
        }

        ValidateOperationId(operationId);
        return hub.Publish(repoId, operationId);
    }

    private static void ValidateOperationId(string operationId)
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
