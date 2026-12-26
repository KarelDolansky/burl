using System.Text;

namespace Burl.Core.Files;

/// <summary>
/// Reads files that git or the user may change at the same time. The handle shares read, write and delete access,
/// so on Windows an open read never makes git fail to delete or rename a file (for example the state files of a
/// rebase it removes at the end).
/// </summary>
internal static class SharedFileReader
{
    private const int BufferSize = 81920;

    /// <summary>
    /// Opens <paramref name="path"/> for reading without blocking writes, deletes or renames by others; null when the
    /// file is missing, also when it disappeared after an earlier check.
    /// </summary>
    public static FileStream? TryOpen(string path)
    {
        try
        {
            return new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.ReadWrite | FileShare.Delete,
                Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
            });
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Reads a small text file; null when it is missing.</summary>
    public static string? TryReadText(string path)
    {
        using var stream = TryOpen(path);
        if (stream is null)
        {
            return null;
        }

        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>Reads the rest of <paramref name="stream"/>; null when it holds more than <paramref name="limit"/> bytes.</summary>
    public static async Task<byte[]?> ReadToEndAsync(FileStream stream, long limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        using var content = new MemoryStream();
        var buffer = new byte[BufferSize];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (content.Length + read > limit)
            {
                return null;
            }

            content.Write(buffer, 0, read);
        }

        return content.ToArray();
    }
}
