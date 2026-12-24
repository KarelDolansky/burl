using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Burl.Core.Storage;

/// <summary>Reads and writes small JSON documents of the user's configuration. Writes are atomic, also when the power fails: temp file on disk, then rename.</summary>
public static class JsonFile
{
    private const int ReplaceAttempts = 5;

    private static readonly TimeSpan ReplacePause = TimeSpan.FromMilliseconds(50);

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) },
    };

    /// <summary>
    /// The document, or <c>null</c> when the file does not exist or is not JSON. A damaged file must not stop Burl: it
    /// is kept as <c>&lt;name&gt;.damaged</c> and reported. A value that does not fit the document, for example one of a
    /// newer version, is left out, so its default applies and the other values are kept.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="damagedFiles">Told about a damaged file.</param>
    /// <param name="findInvalid">The JSON path of a value that has the right type but cannot be used, if any.</param>
    /// <param name="cancellationToken">Stops reading.</param>
    public static async Task<T?> ReadOrSetAsideAsync<T>(
        string path,
        IDamagedFiles damagedFiles,
        Func<T, string?>? findInvalid = null,
        CancellationToken cancellationToken = default)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(damagedFiles);
        if (!File.Exists(path))
        {
            return null;
        }

        var leftOut = new List<LeftOutValue>();
        T document;
        try
        {
            document = await ReadUsableAsync(path, findInvalid, leftOut, cancellationToken);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            damagedFiles.Report(new DamagedFile(path, SetAside(path), ex.Message, []));
            return null;
        }

        if (leftOut.Count > 0)
        {
            var kept = await KeepUsableAsync(path, document, cancellationToken);
            damagedFiles.Report(new DamagedFile(path, kept, string.Join(Environment.NewLine, leftOut.Select(value => value.Reason)), [.. leftOut.Select(value => value.Path)]));
        }

        return document;
    }

    public static async Task WriteAsync<T>(string path, T document, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = $"{path}.{Environment.ProcessId}.tmp";
        try
        {
            await using (var stream = File.Create(temporary))
            {
                await JsonSerializer.SerializeAsync(stream, document, SerializerOptions, cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            await ReplaceAsync(temporary, path, cancellationToken);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    private static async Task<T> ReadUsableAsync<T>(string path, Func<T, string?>? findInvalid, List<LeftOutValue> leftOut, CancellationToken cancellationToken)
        where T : class
    {
        // Another Burl may replace the file meanwhile, which Windows refuses while it is open without this sharing.
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var root = await JsonNode.ParseAsync(stream, cancellationToken: cancellationToken) as JsonObject
            ?? throw new InvalidDataException("The file holds no document.");
        leftOut.AddRange(JsonValues.RemoveNullElements(root).Select(element => new LeftOutValue(element, $"{element} is null.")));
        while (true)
        {
            string? invalid;
            string reason;
            try
            {
                var document = root.Deserialize<T>(SerializerOptions)!;
                invalid = findInvalid?.Invoke(document);
                if (invalid is null)
                {
                    return document;
                }

                reason = $"{invalid} is out of range.";
            }
            catch (JsonException ex) when (ex.Path is not null)
            {
                invalid = ex.Path;
                reason = ex.Message;
            }

            if (!JsonValues.Remove(root, invalid))
            {
                throw new InvalidDataException(reason);
            }

            leftOut.Add(new LeftOutValue(invalid, reason));
        }
    }

    /// <summary>On Windows a virus scanner or a backup that has the file open for a moment refuses the rename.</summary>
    private static async Task ReplaceAsync(string temporary, string path, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(temporary, path, overwrite: true);
                return;
            }
            catch (Exception ex) when (OperatingSystem.IsWindows() && attempt < ReplaceAttempts && ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(ReplacePause * attempt, cancellationToken);
            }
        }
    }

    /// <summary>Replaces the file by its usable values; a file that cannot be written stays as it is until something is saved.</summary>
    /// <returns>Where the original was kept.</returns>
    private static async Task<string?> KeepUsableAsync<T>(string path, T document, CancellationToken cancellationToken)
    {
        string? kept = null;
        try
        {
            File.Copy(path, DamagedName(path), overwrite: true);
            kept = DamagedName(path);
            await WriteAsync(path, document, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The usable values apply now, and are saved with the next change.
        }

        return kept;
    }

    private static string DamagedName(string path) => path + ".damaged";

    private static string? SetAside(string path)
    {
        var kept = DamagedName(path);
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

    private sealed record LeftOutValue(string Path, string Reason);
}
