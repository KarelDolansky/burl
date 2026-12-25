namespace Burl.Core.Watching;

/// <summary>Reports the changes of one repository until disposed.</summary>
public interface IRepositoryWatcher : IAsyncDisposable
{
    /// <summary>Starts watching in the background, unless the watcher was disposed meanwhile. A failure is published, not thrown.</summary>
    void Start();

    /// <summary>
    /// Ends when every later change is reported, or with the watcher; the result is that moment
    /// (<see cref="TimeProvider.GetTimestamp"/>).
    /// </summary>
    Task<long> Watching { get; }

    /// <summary>
    /// Whether everything the views show is reported when it changes, so what was read once stays true until then.
    /// False before the watcher has started, after a failure, and where some changes cannot be seen.
    /// </summary>
    bool ReportsEveryChange { get; }
}
