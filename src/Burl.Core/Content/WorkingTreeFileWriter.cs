using System.Globalization;
using System.Text;
using Burl.Core.Repositories;

namespace Burl.Core.Content;

/// <summary>A working-tree file edited in the diff viewer, to be saved.</summary>
/// <param name="Content">The edited text; its line breaks are rewritten to the file's dominant style.</param>
/// <param name="Encoding">Web name of the encoding to write.</param>
/// <param name="HasByteOrderMark">Write the encoding's byte order mark first.</param>
/// <param name="BaseHash">Hash of the bytes the edit started from: the <c>contentHash</c> of the working-tree read.</param>
public sealed record FileSaveRequest(string Content, string Encoding, bool HasByteOrderMark, string BaseHash);

/// <summary>A saved file.</summary>
/// <param name="ContentHash">Hash of the bytes written, the base of the next save.</param>
/// <param name="Size">Size in bytes.</param>
public sealed record FileSaveResult(string ContentHash, long Size);

/// <summary>
/// Saves a working-tree file edited in the diff viewer (plan 4.9 Editing), the only write Burl v1 makes. The file is
/// replaced atomically and keeps its permissions, encoding, byte order mark and dominant line-ending style.
/// </summary>
public static class WorkingTreeFileWriter
{
    /// <exception cref="ArgumentException">The repository is bare, or the encoding is unknown or has no byte order mark.</exception>
    /// <exception cref="InvalidRepositoryPathException">The path is not allowed, or is not a regular file.</exception>
    /// <exception cref="FileChangedOnDiskException">The file changed or disappeared since the edit started.</exception>
    /// <exception cref="LossyEncodingException">The file has bytes that are not valid in the encoding, so a save would change them.</exception>
    /// <exception cref="UnrepresentableCharactersException">The encoding cannot represent some characters.</exception>
    /// <exception cref="ReadOnlyFileException">The file is read-only.</exception>
    public static async Task<FileSaveResult> SaveAsync(
        RepositoryContext repository,
        string path,
        FileSaveRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(request);
        Writing.RemoteRepositoryReadOnlyException.ThrowIfRemote(repository);
        var workingTree = repository.WorkingTree ?? throw new ArgumentException("A bare repository has no working tree.");
        var location = RepositoryPath.ResolveInWorkingTree(workingTree, path);
        var encoding = TextDecoding.GetEncoding(request.Encoding, new RecordingEncoderFallback(), DecoderFallback.ReplacementFallback);
        var preamble = request.HasByteOrderMark ? encoding.GetPreamble() : [];
        if (request.HasByteOrderMark && preamble.Length == 0)
        {
            throw new ArgumentException($"The encoding '{request.Encoding}' has no byte order mark.");
        }

        switch (FileType.Of(location))
        {
            case FileKind.Missing:
                throw new FileChangedOnDiskException($"'{path}' was deleted after it was opened.") { CurrentHash = null };
            case FileKind.Regular:
                break;
            default:
                throw new InvalidRepositoryPathException($"The path '{path}' is not allowed: it is not a regular file.");
        }

        if (new FileInfo(location).IsReadOnly)
        {
            throw new ReadOnlyFileException($"'{path}' is read-only.");
        }

        var current = await File.ReadAllBytesAsync(location, cancellationToken);
        var currentHash = ContentHash.Of(current);
        if (!string.Equals(currentHash, request.BaseHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new FileChangedOnDiskException($"'{path}' changed on disk after it was opened.") { CurrentHash = currentHash };
        }

        if (!TextDecoding.RoundTrips(current, encoding))
        {
            throw new LossyEncodingException($"'{path}' has bytes that are not valid {encoding.WebName}; saving would replace them. Choose another encoding.");
        }

        var ending = LineEndings.Dominant(Decode(current, encoding));
        var bytes = Encode(LineEndings.Normalize(request.Content, ending), encoding, preamble);
        await ReplaceAsync(location, bytes, cancellationToken);
        return new FileSaveResult(ContentHash.Of(bytes), bytes.Length);
    }

    private static string Decode(byte[] content, Encoding encoding)
    {
        var preamble = encoding.GetPreamble();
        var start = content.AsSpan().StartsWith(preamble) ? preamble.Length : 0;
        return encoding.GetString(content, start, content.Length - start);
    }

    private static byte[] Encode(string text, Encoding encoding, byte[] preamble)
    {
        var fallback = (RecordingEncoderFallback)encoding.EncoderFallback;
        var body = encoding.GetBytes(text);
        var unknown = fallback.TakeCharacters();
        if (unknown.Count > 0)
        {
            throw new UnrepresentableCharactersException(
                $"{encoding.WebName} cannot represent {string.Join(", ", unknown.Take(10).Select(Describe))}{(unknown.Count > 10 ? ", …" : "")}.")
            {
                Encoding = encoding.WebName,
                Characters = unknown,
            };
        }

        return [.. preamble, .. body];
    }

    private static string Describe(string character) =>
        $"'{character}' (U+{char.ConvertToUtf32(character, 0).ToString("X4", CultureInfo.InvariantCulture)})";

    /// <summary>Writes a temporary file next to the target, then swaps it in, so readers never see a partial file and nobody else can read a private one.</summary>
    private static async Task ReplaceAsync(string location, byte[] bytes, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(location)!;
        var temporary = Path.Combine(directory, $".{Path.GetFileName(location)}.{Guid.NewGuid():N}.burl-save");
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.Asynchronous,
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        try
        {
            await using (var stream = new FileStream(temporary, options))
            {
                await stream.WriteAsync(bytes, cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(temporary, File.GetUnixFileMode(location));
            }

            // ReplaceFile on Windows keeps the target's attributes and ACL; on Unix this is rename(2).
            File.Replace(temporary, location, destinationBackupFileName: null);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    /// <summary>Records every character the encoding cannot represent instead of replacing it silently.</summary>
    private sealed class RecordingEncoderFallback : EncoderFallback
    {
        private readonly List<string> _characters = [];

        public override int MaxCharCount => 0;

        public override EncoderFallbackBuffer CreateFallbackBuffer() => new Buffer(this);

        public List<string> TakeCharacters()
        {
            var characters = _characters.Distinct(StringComparer.Ordinal).ToList();
            _characters.Clear();
            return characters;
        }

        private sealed class Buffer(RecordingEncoderFallback owner) : EncoderFallbackBuffer
        {
            public override int Remaining => 0;

            public override bool Fallback(char charUnknown, int index)
            {
                owner._characters.Add(charUnknown.ToString());
                return false;
            }

            public override bool Fallback(char charUnknownHigh, char charUnknownLow, int index)
            {
                owner._characters.Add(new string([charUnknownHigh, charUnknownLow]));
                return false;
            }

            public override char GetNextChar() => '\0';

            public override bool MovePrevious() => false;
        }
    }
}
