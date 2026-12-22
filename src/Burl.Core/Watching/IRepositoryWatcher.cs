namespace Burl.Core.Watching;

/// <summary>Reports the changes of one repository until disposed.</summary>
public interface IRepositoryWatcher : IAsyncDisposable
{
    /// <summary>Starts watching. A failure is published, not thrown.</summary>
    void Start();
}
