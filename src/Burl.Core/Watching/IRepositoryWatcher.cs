namespace Burl.Core.Watching;

/// <summary>Reports the changes of one repository until disposed.</summary>
public interface IRepositoryWatcher : IAsyncDisposable
{
    /// <summary>Starts watching, unless the watcher was disposed meanwhile. A failure is published, not thrown.</summary>
    void Start();

    /// <summary>Ends when every later change is reported, or with the watcher.</summary>
    Task Watching { get; }
}
