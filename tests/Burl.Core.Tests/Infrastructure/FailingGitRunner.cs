using Burl.Core.Git;

namespace Burl.Core.Tests.Infrastructure;

/// <summary>The real runner, whose commands fail when the test says so.</summary>
/// <param name="inner">The real runner.</param>
/// <param name="failure">What a command fails with instead of running; <see langword="null"/> when it runs.</param>
internal sealed class FailingGitRunner(IGitRunner inner, Func<GitRequest, Exception?> failure) : IGitRunner
{
    public Task<GitResult> RunAsync(GitRequest request, CancellationToken cancellationToken) =>
        failure(request) is { } exception ? Task.FromException<GitResult>(exception) : inner.RunAsync(request, cancellationToken);

    public Task<GitResult> RunStreamingAsync(GitRequest request, Func<Stream, CancellationToken, Task> readOutput, CancellationToken cancellationToken) =>
        failure(request) is { } exception ? Task.FromException<GitResult>(exception) : inner.RunStreamingAsync(request, readOutput, cancellationToken);

    public Task<GitResult> RunInteractiveAsync(GitRequest request, Func<Stream, Stream, CancellationToken, Task> session, CancellationToken cancellationToken) =>
        failure(request) is { } exception ? Task.FromException<GitResult>(exception) : inner.RunInteractiveAsync(request, session, cancellationToken);
}
