using Burl.Core.Git;

namespace Burl.Core.Tests.Infrastructure;

/// <summary>
/// Wraps the real runner, records its invocations and can stop the streaming and interactive ones (as if git was
/// killed).
/// </summary>
internal sealed class ObservedGitRunner(IGitRunner inner) : IGitRunner, IDisposable
{
    private readonly Lock _lock = new();
    private readonly List<CancellationTokenSource> _running = [];

    public List<GitRequest> StreamingRequests { get; } = [];

    public List<GitRequest> Requests { get; } = [];

    public Task<GitResult> RunAsync(GitRequest request, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            Requests.Add(request);
        }

        return inner.RunAsync(request, cancellationToken);
    }

    public Task<GitResult> RunStreamingAsync(
        GitRequest request,
        Func<Stream, CancellationToken, Task> readOutput,
        CancellationToken cancellationToken)
    {
        var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (_lock)
        {
            StreamingRequests.Add(request);
            _running.Add(stop);
        }

        return inner.RunStreamingAsync(request, readOutput, stop.Token);
    }

    public Task<GitResult> RunInteractiveAsync(
        GitRequest request,
        Func<Stream, Stream, CancellationToken, Task> session,
        CancellationToken cancellationToken)
    {
        var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (_lock)
        {
            StreamingRequests.Add(request);
            _running.Add(stop);
        }

        return inner.RunInteractiveAsync(request, session, stop.Token);
    }

    public async Task StopAllAsync()
    {
        List<CancellationTokenSource> running;
        lock (_lock)
        {
            running = [.. _running];
        }

        foreach (var stop in running)
        {
            await stop.CancelAsync();
        }
    }

    public void Dispose()
    {
        foreach (var stop in _running)
        {
            stop.Dispose();
        }
    }
}
