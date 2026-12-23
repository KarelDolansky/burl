namespace Burl.Core.Writing;

/// <summary>What runs in one repository: one write at a time, and at most one background fetch beside them.</summary>
internal sealed class RepositoryGate
{
    private readonly Lock _lock = new();
    private int _network;
    private BackgroundRun? _background;

    /// <summary>Held by the write that runs.</summary>
    public SemaphoreSlim Writes { get; } = new(1, 1);

    /// <summary>Stops the background run, waits for its end and lets no other start until <see cref="LeaveNetwork"/>.</summary>
    public async Task EnterNetworkAsync(CancellationToken cancellationToken)
    {
        BackgroundRun? background;
        lock (_lock)
        {
            _network++;
            background = _background;
            background?.Stop();
        }

        if (background is null)
        {
            return;
        }

        try
        {
            await background.Ended.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            LeaveNetwork();
            throw;
        }
    }

    public void LeaveNetwork()
    {
        lock (_lock)
        {
            _network--;
        }
    }

    /// <summary>Null while a network write or another background run is under way.</summary>
    public BackgroundRun? TryStartBackground(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            return _network > 0 || _background is not null ? null : _background = new BackgroundRun(cancellationToken);
        }
    }

    public Task EndBackgroundAsync(BackgroundRun run)
    {
        lock (_lock)
        {
            _background = null;
        }

        return run.EndAsync();
    }

    /// <summary>One background run. <see cref="Stop"/> is called under the gate's lock and never after the run was taken out of the gate.</summary>
    internal sealed class BackgroundRun(CancellationToken cancellationToken)
    {
        private readonly CancellationTokenSource _cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Task _stopping = Task.CompletedTask;

        public CancellationToken Token => _cancellation.Token;

        public Task Ended => _ended.Task;

        public void Stop()
        {
            if (!_cancellation.IsCancellationRequested)
            {
                _stopping = _cancellation.CancelAsync();
            }
        }

        public async Task EndAsync()
        {
            await _stopping;
            _cancellation.Dispose();
            _ended.SetResult();
        }
    }
}
