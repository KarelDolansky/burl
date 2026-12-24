using Burl.Core.Storage;
using Microsoft.Extensions.Options;

namespace Burl.Core.Trust;

/// <summary>
/// Keeps trusted repository paths in a JSON file, written atomically (temp file, then rename). Paths are compared
/// case-insensitively on Windows, where the file system is. With a damaged file, no repository is trusted.
/// </summary>
public sealed class JsonRepositoryTrustStore(IOptions<TrustStoreOptions> options, IDamagedFiles damagedFiles) : IRepositoryTrustStore, IDisposable
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private SortedSet<string>? _paths;

    public async Task<bool> IsTrustedAsync(string repositoryPath, CancellationToken cancellationToken)
    {
        var key = Normalise(repositoryPath);
        return await ReadAsync(paths => paths.Contains(key), cancellationToken);
    }

    public async Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken) =>
        await ReadAsync(paths => (IReadOnlyList<string>)[.. paths], cancellationToken);

    public Task TrustAsync(string repositoryPath, CancellationToken cancellationToken)
    {
        var key = Normalise(repositoryPath);
        return ChangeAsync(paths => paths.Add(key), cancellationToken);
    }

    public Task RevokeAsync(string repositoryPath, CancellationToken cancellationToken)
    {
        var key = Normalise(repositoryPath);
        return ChangeAsync(paths => paths.Remove(key), cancellationToken);
    }

    public void Dispose() => _gate.Dispose();

    private async Task<T> ReadAsync<T>(Func<SortedSet<string>, T> read, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return read(_paths ??= await LoadAsync(cancellationToken));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The change counts only once it is saved: a failed save leaves the decision as it was.</summary>
    private async Task ChangeAsync(Func<SortedSet<string>, bool> change, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            _paths ??= await LoadAsync(cancellationToken);
            var changed = new SortedSet<string>(_paths, PathComparer);
            if (change(changed))
            {
                await SaveAsync(changed, cancellationToken);
                _paths = changed;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<SortedSet<string>> LoadAsync(CancellationToken cancellationToken)
    {
        var document = await JsonFile.ReadOrSetAsideAsync<TrustDocument>(options.Value.FilePath, damagedFiles, cancellationToken: cancellationToken);
        return new SortedSet<string>(document?.Repositories ?? [], PathComparer);
    }

    private Task SaveAsync(SortedSet<string> paths, CancellationToken cancellationToken) =>
        JsonFile.WriteAsync(options.Value.FilePath, new TrustDocument([.. paths]), cancellationToken);

    private static string Normalise(string repositoryPath) =>
        Ssh.SshLocation.TryParse(repositoryPath, out var remote)
            ? remote.ToString()
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(repositoryPath));

    private sealed record TrustDocument(IReadOnlyList<string> Repositories);
}
