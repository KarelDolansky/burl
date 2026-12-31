using Burl.Core.Git;
using Burl.Core.Remotes;
using Burl.Core.Repositories;
using Burl.Core.Writing;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace Burl.Host.Features.Remotes;

/// <param name="Remote">A configured remote; omit to fetch all of them.</param>
/// <param name="OperationId">Id the client subscribed to for progress (letters, digits and '-', at most 64).</param>
public sealed record FetchRequest(string? Remote, string? OperationId);

/// <param name="Branch">The branch the user saw as the current one; omit for whichever is.</param>
/// <param name="Mode">Default follows pull.rebase/pull.ff and otherwise only fast-forwards.</param>
/// <param name="OperationId">Id the client subscribed to for progress.</param>
public sealed record PullRequest(string? Branch, PullMode? Mode, string? OperationId);

/// <param name="Branch">The branch the user saw as the current one; omit for whichever is.</param>
/// <param name="Remote">Remote for a branch without an upstream of the same name; it becomes the upstream. Omit to push to the upstream.</param>
/// <param name="Commit">The commit that the user saw as the last one of the branch; omit for whichever is.</param>
/// <param name="ForceWithLease">Replace the remote branch if it is still where this repository last fetched it and that commit is part of the branch.</param>
/// <param name="OperationId">Id the client subscribed to for progress.</param>
public sealed record PushRequest(string? Branch, string? Remote, string? Commit, bool? ForceWithLease, string? OperationId);

/// <param name="StoppedIn">The merge or rebase that stopped with conflicts; null when the pull completed.</param>
public sealed record PullResponse(OperationInProgress? StoppedIn);

/// <summary>Fetch, pull and push with progress as server-sent events.</summary>
internal static class RemoteEndpoints
{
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
            .WithDescription("Fetches one remote or all, as configured. 409 fetch-overwrites-branches when a refspec may replace or delete local branches; 409 remote-names-collide with git's output when the disk does not tell upper and lower case apart and the remote has names that differ only in it; 422 remote-authentication-failed when credentials are missing or refused; 422 git-refused with git's output for other failures.");

        repo.MapPost("/pull", PullAsync)
            .WithName("Pull")
            .WithDescription("Pulls the upstream into the current branch. 409 no-current-branch, branch-changed when it is not the given one, upstream-missing, or pull-not-fast-forward (choose merge or rebase); 409 fetch-overwrites-branches and remote-names-collide like fetch, names-shared like switching; 409 operation-in-progress during a merge or cherry-pick; 409 files-in-the-way, files-held, names-too-long, contents-not-downloaded, contents-damaged, filter-failed, disk-full, local-changes-in-the-way, marked-files-changed, binary-as-text, always-changed, renamed-in-case, filtered-away, commits-not-downloaded, identity-missing and changes-put-aside like merge, after the fetch; conflicts return stoppedIn, another stop is 409 operation-stopped with git's output. Aborting the request stops git only until it changes files, which the progress says with canCancel.");

        repo.MapGet("/push/preview", PreviewPushAsync)
            .WithName("PreviewPush")
            .WithDescription("What a push of the current branch to a remote would send, as far as this repository knows from the last fetch or push; asks no server. 409 branch-changed when another branch is checked out, no-current-branch when it has no commits.");

        repo.MapPost("/push", PushAsync)
            .WithName("Push")
            .WithDescription("Pushes the current branch to its upstream of the same name, or to the given remote and tracks it. 409 branch-changed when it is not the given one, branch-moved when it is at another commit, upstream-missing, or push-rejected with the reason: fetch-first, non-fast-forward with the commits that forcing it would delete from the remote (replaced: count, latest, isWholeBranch), stale-info when the remote branch moved since the last fetch, not-integrated when it has fetched commits that the branch never had, remote-rejected or other. 409 commits-not-downloaded when a forced push would delete history that a shallow clone does not have, and nothing is pushed; names-shared like switching.");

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
        return OperationProgressStream.Subscribe(hub, repoId, operationId, lifetime, cancellationToken);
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
        using var progress = OperationProgressStream.Publish(hub, repoId, request.OperationId);
        await RemoteService.FetchAsync(writer, repository, request.Remote, progress, options.Value.NetworkTimeout, cancellationToken);
        return TypedResults.NoContent();
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="request">How to combine the commits.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="writer">Runs write operations.</param>
    /// <param name="hub">Progress of running operations.</param>
    /// <param name="options">The network time limit.</param>
    /// <param name="cancellationToken">Request aborted; stops git until it changes files.</param>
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
        using var progress = OperationProgressStream.Publish(hub, repoId, request.OperationId);
        var result = await RemoteService.PullAsync(writer, repository, request.Branch, request.Mode ?? PullMode.Default, progress, options.Value.NetworkTimeout, cancellationToken);
        return new PullResponse(result.StoppedIn);
    }

    /// <param name="repoId">Id from <c>POST /api/repos/open</c>.</param>
    /// <param name="branch">The branch the user saw as the current one.</param>
    /// <param name="remote">A configured remote.</param>
    /// <param name="registry">Open repositories.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    private static Task<PushPreview> PreviewPushAsync(string repoId, string branch, string remote, RepositoryRegistry registry, CancellationToken cancellationToken) =>
        PushPreview.ReadAsync(registry.Get(repoId), branch, remote, cancellationToken);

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
        using var progress = OperationProgressStream.Publish(hub, repoId, request.OperationId);
        return await RemoteService.PushAsync(
            writer, repository, request.Branch, request.Remote, request.Commit, request.ForceWithLease ?? false, progress, options.Value.NetworkTimeout, cancellationToken);
    }
}
