using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Burl.Core.Storage;

/// <summary>
/// Directories with copies of files, one for each time that something was changed. A manifest in each says what is in it; its
/// name starts with the time.
/// </summary>
/// <param name="root">Where the directories are.</param>
/// <param name="retention">How long they are kept.</param>
/// <param name="time">The clock.</param>
/// <param name="onNotRemoved">Told the name of a directory that could not be deleted.</param>
internal sealed partial class CopyDirectories(string root, TimeSpan retention, TimeProvider time, Action<string, Exception> onNotRemoved)
{
    private const string ManifestName = "manifest.json";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public (DirectoryInfo Directory, DateTimeOffset Created) Create()
    {
        var now = time.GetUtcNow();
        var name = $"{now.ToString("yyyyMMdd'T'HHmmssfff", CultureInfo.InvariantCulture)}-{Guid.NewGuid():N}"[..27];
        return (Directory.CreateDirectory(Path.Combine(root, name)), now);
    }

    public List<DirectoryInfo> NewestFirst()
    {
        var directory = new DirectoryInfo(root);
        return directory.Exists
            ? [.. directory.EnumerateDirectories().Where(copies => NamePattern().IsMatch(copies.Name)).OrderByDescending(copies => copies.Name, StringComparer.Ordinal)]
            : [];
    }

    public bool IsExpired(DirectoryInfo directory) => directory.CreationTimeUtc < (time.GetUtcNow() - retention).UtcDateTime;

    /// <summary>
    /// Removes a directory, its manifest first: without one, a copy that another program holds open belongs to nothing.
    /// It is removed after the retention, and must not stop what is going on.
    /// </summary>
    public void Remove(DirectoryInfo directory)
    {
        try
        {
            File.Delete(Path.Combine(directory.FullName, ManifestName));
            if (OperatingSystem.IsWindows())
            {
                foreach (var copy in directory.EnumerateFiles().Where(file => file.IsReadOnly))
                {
                    copy.IsReadOnly = false;
                }
            }

            directory.Delete(recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            onNotRemoved(directory.Name, exception);
        }
    }

    /// <returns><see langword="null"/> when nothing has this name, or the manifest is damaged or was not written: nothing was changed then.</returns>
    public async Task<T?> ReadManifestAsync<T>(string name, CancellationToken cancellationToken)
        where T : class
    {
        if (!NamePattern().IsMatch(name))
        {
            return null;
        }

        try
        {
            await using var stream = File.OpenRead(Path.Combine(root, name, ManifestName));
            return await JsonSerializer.DeserializeAsync<T>(stream, Json, cancellationToken);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            return null;
        }
    }

    public async Task WriteManifestAsync<T>(string name, T manifest, CancellationToken cancellationToken)
    {
        var directory = Path.Combine(root, name);
        var temporary = Path.Combine(directory, ManifestName + ".tmp");
        await using (var stream = File.Create(temporary))
        {
            await JsonSerializer.SerializeAsync(stream, manifest, Json, cancellationToken);
            stream.Flush(flushToDisk: true);
        }

        var file = Path.Combine(directory, ManifestName);
        File.Move(temporary, file, overwrite: true);
        await DiskFlush.FilesAsync([file], cancellationToken);
    }

    [GeneratedRegex("^[0-9]{8}T[0-9]{9}-[0-9a-f]{8}$")]
    private static partial Regex NamePattern();
}
