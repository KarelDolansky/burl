namespace Burl.Core.Files;

/// <summary>
/// Looks at files without waiting for their drive longer than the caller wants to. On a drive that does not answer,
/// even the question whether a file exists blocks its thread, for minutes or until the drive is back, and nothing can
/// cancel it. So only one look runs at a time: however many callers ask, they take one thread, and none from the thread
/// pool that serves everything else.
/// </summary>
/// <param name="path">What is looked at, for the message.</param>
/// <param name="look">Looks at the files.</param>
/// <param name="time">Measures the waiting.</param>
internal sealed class DriveLook<T>(string path, Func<T> look, TimeProvider time)
{
    private readonly Lock _lock = new();
    private Task _running = Task.CompletedTask;
    private Task<T>? _next;
    private long _started;

    /// <summary>
    /// What a look says that starts after this call: one that is running may have passed a file before it changed. The
    /// callers that wait for it share the next one.
    /// </summary>
    /// <param name="limit">Longest wait, counted from the start of the look that is running.</param>
    /// <param name="cancellationToken">Ends the waiting; the look goes on.</param>
    /// <exception cref="DriveNotRespondingException">There was no answer within <paramref name="limit"/>.</exception>
    public async Task<T> RunAsync(TimeSpan limit, CancellationToken cancellationToken)
    {
        Task<T> answer;
        var waited = TimeSpan.Zero;
        lock (_lock)
        {
            if (!_running.IsCompleted)
            {
                waited = time.GetElapsedTime(_started);
                _next ??= StartAfterAsync(_running);
            }

            answer = _next ?? Start();
        }

        try
        {
            return await answer.WaitAsync(waited < limit ? limit - waited : TimeSpan.Zero, time, cancellationToken);
        }
        catch (TimeoutException e)
        {
            throw DriveNotRespondingException.For(path, e);
        }
    }

    private async Task<T> StartAfterAsync(Task running)
    {
        await running.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ForceYielding);
        Task<T> next;
        lock (_lock)
        {
            _next = null;
            next = Start();
        }

        return await next;
    }

    /// <summary>Starts a look; called with the lock held.</summary>
    private Task<T> Start()
    {
        _started = time.GetTimestamp();
        var started = BlockingThreads.Shared.RunAsync(look);
        _running = started;
        return started;
    }
}
