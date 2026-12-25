namespace Burl.Core.Storage;

/// <summary>
/// Temporary directories of this process (owner-only on Unix): each caller works in its own one, deleted when its
/// <see cref="Scratch"/> is disposed, at the latest when Burl ends.
/// </summary>
public sealed class SessionTempDirectory : IDisposable
{
    private readonly Lock _lock = new();
    private readonly HashSet<string> _existing = new(StringComparer.Ordinal);
    private bool _disposed;

    /// <summary>The directories that are not deleted yet.</summary>
    internal IReadOnlyList<string> Existing
    {
        get
        {
            lock (_lock)
            {
                return [.. _existing];
            }
        }
    }

    /// <summary>A new empty directory.</summary>
    /// <exception cref="ObjectDisposedException">Burl ends.</exception>
    public Scratch CreateScratch()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var path = Directory.CreateTempSubdirectory("burl-").FullName;
            _existing.Add(path);
            return new Scratch(this, path);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _existing.RemoveWhere(TryDelete);
        }
    }

    private void Delete(string path)
    {
        lock (_lock)
        {
            if (_existing.Contains(path) && TryDelete(path))
            {
                _existing.Remove(path);
            }
        }
    }

    /// <summary>On Windows a virus scanner can hold a new file open; the work done with the directory is finished all the same.</summary>
    /// <returns>Whether the directory is gone.</returns>
    private static bool TryDelete(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>A temporary directory, deleted on dispose.</summary>
    public sealed class Scratch : IDisposable
    {
        private readonly SessionTempDirectory _owner;

        internal Scratch(SessionTempDirectory owner, string path)
        {
            _owner = owner;
            Path = path;
        }

        public string Path { get; }

        /// <summary>Never throws: a directory that cannot be deleted now is deleted when Burl ends.</summary>
        public void Dispose() => _owner.Delete(Path);
    }
}
