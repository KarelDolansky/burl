namespace Burl.Core.Files;

/// <summary>
/// Threads for work that a drive without a connection may block for minutes, apart from the thread pool, which serves
/// everything else. A thread that has nothing to do waits for more work a while before it ends: starting one costs more
/// than a look at some files.
/// </summary>
internal sealed class BlockingThreads(TimeSpan idleLimit) : TaskScheduler
{
    private const TaskCreationOptions Options = TaskCreationOptions.DenyChildAttach | TaskCreationOptions.RunContinuationsAsynchronously;

    public static readonly BlockingThreads Shared = new(TimeSpan.FromSeconds(10));

    private readonly object _lock = new();
    private readonly Queue<Task> _waiting = new();
    private int _idle;

    public Task<T> RunAsync<T>(Func<T> work) => Task.Factory.StartNew(work, CancellationToken.None, Options, this);

    public Task RunAsync(Action work) => Task.Factory.StartNew(work, CancellationToken.None, Options, this);

    protected override void QueueTask(Task task)
    {
        lock (_lock)
        {
            _waiting.Enqueue(task);
            if (_idle >= _waiting.Count)
            {
                Monitor.Pulse(_lock);
                return;
            }
        }

        new Thread(Work) { IsBackground = true, Name = "Burl blocking" }.UnsafeStart();
    }

    /// <summary>Never on the thread of the caller, which must not block.</summary>
    protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;

    protected override IEnumerable<Task> GetScheduledTasks()
    {
        lock (_lock)
        {
            return [.. _waiting];
        }
    }

    private void Work()
    {
        while (Next() is { } task)
        {
            TryExecuteTask(task);
        }
    }

    /// <summary>The next task; null when there was none for as long as a thread waits.</summary>
    private Task? Next()
    {
        lock (_lock)
        {
            _idle++;
            try
            {
                while (_waiting.Count == 0)
                {
                    if (!Monitor.Wait(_lock, idleLimit) && _waiting.Count == 0)
                    {
                        return null;
                    }
                }

                return _waiting.Dequeue();
            }
            finally
            {
                _idle--;
            }
        }
    }
}
