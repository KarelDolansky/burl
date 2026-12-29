namespace Burl.Core.Writing;

/// <summary>
/// Keeps the settings for all repositories as they are while a write runs: it checks what git is going to do with the settings it
/// has read, and git reads them again for every command.
/// </summary>
internal sealed class SettingsHold
{
    private readonly Lock _lock = new();
    private int _writes;
    private TaskCompletionSource? _writesEnded;
    private TaskCompletionSource? _changeEnded;

    /// <summary>Held by the change that runs or waits for the writes.</summary>
    private SemaphoreSlim Changes { get; } = new(1, 1);

    /// <summary>Waits for a running change of the settings and lets no other start until the result is disposed.</summary>
    public async Task<IDisposable> KeepAsync(CancellationToken cancellationToken)
    {
        while (TryStartWrite() is { } change)
        {
            await change.WaitAsync(cancellationToken);
        }

        return new Hold(EndWrite);
    }

    /// <summary>Waits for the writes that run and lets no other start until the result is disposed.</summary>
    /// <param name="limit">Longest wait for the writes. Others may start meanwhile.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <returns><see langword="null"/> when there was a write all the time.</returns>
    public async Task<IDisposable?> TryChangeAsync(TimeSpan limit, CancellationToken cancellationToken)
    {
        await Changes.WaitAsync(cancellationToken);
        var isStarted = false;
        try
        {
            using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            patience.CancelAfter(limit);
            while (TryStartChange() is { } writes)
            {
                await writes.WaitAsync(patience.Token);
            }

            isStarted = true;
            return new Hold(EndChange);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            if (!isStarted)
            {
                Changes.Release();
            }
        }
    }

    /// <returns>The end of the change that is in the way.</returns>
    private Task? TryStartWrite()
    {
        lock (_lock)
        {
            if (_changeEnded is not null)
            {
                return _changeEnded.Task;
            }

            _writes++;
            return null;
        }
    }

    private void EndWrite()
    {
        lock (_lock)
        {
            if (--_writes == 0)
            {
                _writesEnded?.SetResult();
                _writesEnded = null;
            }
        }
    }

    /// <returns>The end of the writes that are in the way.</returns>
    private Task? TryStartChange()
    {
        lock (_lock)
        {
            if (_writes > 0)
            {
                return (_writesEnded ??= NewEnd()).Task;
            }

            _changeEnded = NewEnd();
            return null;
        }
    }

    private void EndChange()
    {
        lock (_lock)
        {
            _changeEnded!.SetResult();
            _changeEnded = null;
        }

        Changes.Release();
    }

    private static TaskCompletionSource NewEnd() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class Hold(Action end) : IDisposable
    {
        private Action? _end = end;

        public void Dispose() => Interlocked.Exchange(ref _end, null)?.Invoke();
    }
}
