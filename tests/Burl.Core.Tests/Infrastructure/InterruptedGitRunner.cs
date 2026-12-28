using Burl.Core.Git;

namespace Burl.Core.Tests.Infrastructure;

/// <summary>Runs only the first write commands of a repair, as when the power fails in the middle of it.</summary>
/// <param name="inner">The real runner.</param>
/// <param name="commands">The number of the write command that does not run any more.</param>
internal sealed class InterruptedGitRunner(IGitRunner inner, int commands) : IGitRunner
{
    private int _started;

    public Task<GitResult> RunAsync(GitRequest request, CancellationToken cancellationToken) =>
        request.Writes && Interlocked.Increment(ref _started) >= commands ? throw new PowerFailureException() : inner.RunAsync(request, cancellationToken);

    public Task<GitResult> RunStreamingAsync(GitRequest request, Func<Stream, CancellationToken, Task> readOutput, CancellationToken cancellationToken) =>
        inner.RunStreamingAsync(request, readOutput, cancellationToken);

    public Task<GitResult> RunInteractiveAsync(GitRequest request, Func<Stream, Stream, CancellationToken, Task> session, CancellationToken cancellationToken) =>
        inner.RunInteractiveAsync(request, session, cancellationToken);
}

internal sealed class PowerFailureException : Exception;
