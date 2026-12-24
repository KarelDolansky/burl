using System.Text.Json;
using System.Text.Json.Serialization;

namespace Burl.Core.Storage;

/// <summary>Reads and writes small JSON documents of the user's configuration. Writes are atomic, also when the power fails: temp file on disk, then rename.</summary>
public static class JsonFile
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>
    /// The document, or <c>null</c> when the file does not exist or is damaged. A damaged file must not stop Burl: it is
    /// kept as <c>&lt;name&gt;.damaged</c> and reported, and the caller goes on with its defaults.
    /// </summary>
    public static async Task<T?> ReadOrSetAsideAsync<T>(string path, IDamagedFiles damagedFiles, CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(damagedFiles);
        try
        {
            return await ReadAsync<T>(path, cancellationToken);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            damagedFiles.Report(new DamagedFile(path, SetAside(path), ex.Message));
            return null;
        }
    }

    /// <summary>The document, or <c>null</c> when the file does not exist.</summary>
    /// <exception cref="JsonException">The file is not JSON, or not of this document.</exception>
    /// <exception cref="InvalidDataException">The file exists but holds no document.</exception>
    public static async Task<T?> ReadAsync<T>(string path, CancellationToken cancellationToken)
        where T : class
    {
        if (!File.Exists(path))
        {
            return null;
        }

        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<T>(stream, SerializerOptions, cancellationToken)
            ?? throw new InvalidDataException($"The file '{path}' is empty.");
    }

    public static async Task WriteAsync<T>(string path, T document, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + ".tmp";
        try
        {
            await using (var stream = File.Create(temporary))
            {
                await JsonSerializer.SerializeAsync(stream, document, SerializerOptions, cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    private static string? SetAside(string path)
    {
        var kept = path + ".damaged";
        try
        {
            File.Move(path, kept, overwrite: true);
            return kept;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
