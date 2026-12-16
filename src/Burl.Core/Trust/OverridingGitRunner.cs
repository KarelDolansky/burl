using Burl.Core.Git;

namespace Burl.Core.Trust;

/// <summary>Adds fixed <c>-c</c> overrides to every request, ahead of the request's own.</summary>
public sealed class OverridingGitRunner(IGitRunner inner, IReadOnlyList<KeyValuePair<string, string>> overrides) : IGitRunner
{
    public IReadOnlyList<KeyValuePair<string, string>> Overrides => overrides;

    public Task<GitResult> RunAsync(GitRequest request, CancellationToken cancellationToken) =>
        inner.RunAsync(Apply(request), cancellationToken);

    public Task<GitResult> RunStreamingAsync(
        GitRequest request,
        Func<Stream, CancellationToken, Task> readOutput,
        CancellationToken cancellationToken) =>
        inner.RunStreamingAsync(Apply(request), readOutput, cancellationToken);

    public Task<GitResult> RunInteractiveAsync(
        GitRequest request,
        Func<Stream, Stream, CancellationToken, Task> session,
        CancellationToken cancellationToken) =>
        inner.RunInteractiveAsync(Apply(request), session, cancellationToken);

    private GitRequest Apply(GitRequest request) =>
        overrides.Count == 0 ? request : request with { ConfigOverrides = [.. overrides, .. request.ConfigOverrides] };
}
