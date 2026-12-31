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
    private readonly List<Task> _sessions = [];
    private int _active;

    public List<GitRequest> StreamingRequests { get; } = [];

    public List<GitRequest> Requests { get; } = [];

    /// <summary>Called after each command of <see cref="RunAsync"/>, for what other programs do meanwhile.</summary>
    public Action<GitRequest>? Meanwhile { get; init; }

    /// <summary>Which streaming commands fail without running.</summary>
    public Func<GitRequest, bool> FailsStreaming { get; init; } = _ => false;

    /// <summary>The most <see cref="RunAsync"/> calls that ran at the same time.</summary>
    public int MostAtOnce { get; private set; }

    public async Task<GitResult> RunAsync(GitRequest request, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            Requests.Add(request);
            MostAtOnce = Math.Max(MostAtOnce, ++_active);
        }

        try
        {
            var result = await inner.RunAsync(request, cancellationToken);
            Meanwhile?.Invoke(request);
            return result;
        }
        finally
        {
            lock (_lock)
            {
                _active--;
            }
        }
    }

    public Task<GitResult> RunStreamingAsync(
        GitRequest request,
        Func<Stream, CancellationToken, Task> readOutput,
        CancellationToken cancellationToken)
    {
        if (FailsStreaming(request))
        {
            throw new GitCommandFailedException(request.ToString(), 128, "fatal: not now");
        }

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

        var result = inner.RunInteractiveAsync(request, session, stop.Token);
        lock (_lock)
        {
            _sessions.Add(result);
        }

        return result;
    }

    /// <summary>Waits until every process started by <see cref="RunInteractiveAsync"/> has exited.</summary>
    public Task AllEndedAsync()
    {
        lock (_lock)
        {
            return Task.WhenAll(_sessions);
        }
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
