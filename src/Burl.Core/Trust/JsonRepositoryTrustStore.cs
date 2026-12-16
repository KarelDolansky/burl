using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Burl.Core.Trust;

/// <summary>
/// Keeps trusted repository paths in a JSON file, written atomically (temp file, then rename). Paths are compared
/// case-insensitively on Windows, where the file system is.
/// </summary>
public sealed class JsonRepositoryTrustStore(IOptions<TrustStoreOptions> options) : IRepositoryTrustStore, IDisposable
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private SortedSet<string>? _paths;

    public async Task<bool> IsTrustedAsync(string repositoryPath, CancellationToken cancellationToken)
    {
        var key = Normalise(repositoryPath);
        return await WithPathsAsync(paths => paths.Contains(key), save: false, cancellationToken);
    }

    public async Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken) =>
        await WithPathsAsync(paths => (IReadOnlyList<string>)[.. paths], save: false, cancellationToken);

    public Task TrustAsync(string repositoryPath, CancellationToken cancellationToken)
    {
        var key = Normalise(repositoryPath);
        return WithPathsAsync(paths => paths.Add(key), save: true, cancellationToken);
    }

    public Task RevokeAsync(string repositoryPath, CancellationToken cancellationToken)
    {
        var key = Normalise(repositoryPath);
        return WithPathsAsync(paths => paths.Remove(key), save: true, cancellationToken);
    }

    public void Dispose() => _gate.Dispose();

    private async Task<T> WithPathsAsync<T>(Func<SortedSet<string>, T> action, bool save, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            _paths ??= await LoadAsync(cancellationToken);
            var result = action(_paths);
            if (save)
            {
                await SaveAsync(_paths, cancellationToken);
            }

            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<SortedSet<string>> LoadAsync(CancellationToken cancellationToken)
    {
        var path = options.Value.FilePath;
        if (!File.Exists(path))
        {
            return new SortedSet<string>(PathComparer);
        }

        await using var stream = File.OpenRead(path);
        var document = await JsonSerializer.DeserializeAsync<TrustDocument>(stream, SerializerOptions, cancellationToken)
            ?? throw new InvalidDataException($"The trust store '{path}' is empty.");
        return new SortedSet<string>(document.Repositories, PathComparer);
    }

    private async Task SaveAsync(SortedSet<string> paths, CancellationToken cancellationToken)
    {
        var path = options.Value.FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + ".tmp";
        await using (var stream = File.Create(temporary))
        {
            await JsonSerializer.SerializeAsync(stream, new TrustDocument([.. paths]), SerializerOptions, cancellationToken);
        }

        File.Move(temporary, path, overwrite: true);
    }

    private static string Normalise(string repositoryPath) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(repositoryPath));

    private sealed record TrustDocument(IReadOnlyList<string> Repositories);
}
