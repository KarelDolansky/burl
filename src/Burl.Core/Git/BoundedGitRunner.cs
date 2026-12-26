namespace Burl.Core.Git;

/// <summary>
/// Runs git for one repository only. When git does not recognize the repository, as with a damaged HEAD, it looks for one in
/// the folders above, and a command would work with a repository that Burl did not open.
/// </summary>
/// <param name="inner">Runs the requests.</param>
/// <param name="searchEnd">The folder above the repository; <see langword="null"/> when there is none.</param>
public sealed class BoundedGitRunner(IGitRunner inner, string? searchEnd) : IGitRunner
{
    public Task<GitResult> RunAsync(GitRequest request, CancellationToken cancellationToken) =>
        inner.RunAsync(Bound(request), cancellationToken);

    public Task<GitResult> RunStreamingAsync(
        GitRequest request,
        Func<Stream, CancellationToken, Task> readOutput,
        CancellationToken cancellationToken) =>
        inner.RunStreamingAsync(Bound(request), readOutput, cancellationToken);

    public Task<GitResult> RunInteractiveAsync(
        GitRequest request,
        Func<Stream, Stream, CancellationToken, Task> session,
        CancellationToken cancellationToken) =>
        inner.RunInteractiveAsync(Bound(request), session, cancellationToken);

    private GitRequest Bound(GitRequest request) => request with { SearchEnd = searchEnd };
}
