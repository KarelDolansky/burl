using System.Text.Json;
using System.Text.Json.Serialization;

namespace Burl.Core.Storage;

/// <summary>Reads and writes small JSON documents of the user's configuration. Writes are atomic: temp file, then rename.</summary>
public static class JsonFile
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>The document, or <c>null</c> when the file does not exist.</summary>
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
        await using (var stream = File.Create(temporary))
        {
            await JsonSerializer.SerializeAsync(stream, document, SerializerOptions, cancellationToken);
        }

        File.Move(temporary, path, overwrite: true);
    }
}
