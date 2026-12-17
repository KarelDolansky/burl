namespace Burl.Core.Storage;

/// <summary>
/// A private temporary directory for this process (owner-only on Unix), created on first use and deleted on dispose.
/// Each caller works in its own scratch subdirectory, deleted when the scratch is disposed.
/// </summary>
public sealed class SessionTempDirectory : IDisposable
{
    private readonly Lock _lock = new();
    private string? _path;
    private bool _disposed;

    /// <summary>A new empty subdirectory.</summary>
    /// <exception cref="ObjectDisposedException">The session directory was deleted.</exception>
    public Scratch CreateScratch()
    {
        string root;
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            root = _path ??= Create();
        }

        return new Scratch(Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            if (_path is not null && Directory.Exists(_path))
            {
                Directory.Delete(_path, recursive: true);
            }
        }
    }

    private static string Create()
    {
        var path = Path.Combine(Path.GetTempPath(), "burl-session-" + Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsWindows())
        {
            // The user's temp directory is already private to the user on Windows.
            return Directory.CreateDirectory(path).FullName;
        }

        return Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute).FullName;
    }

    /// <summary>A subdirectory of the session directory, deleted on dispose.</summary>
    public sealed class Scratch(string path) : IDisposable
    {
        public string Path { get; } = path;

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
