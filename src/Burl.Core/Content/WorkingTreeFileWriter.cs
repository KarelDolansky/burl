using System.Globalization;
using System.Text;
using Burl.Core.Diff;
using Burl.Core.Repositories;
using Burl.Core.Storage;
using Burl.Core.Writing;

namespace Burl.Core.Content;

/// <summary>A working-tree file edited in the diff viewer, to be saved.</summary>
/// <param name="Content">The edited text; its line breaks are rewritten to those of the file.</param>
/// <param name="Encoding">Web name of the encoding to write.</param>
/// <param name="HasByteOrderMark">Write the encoding's byte order mark first.</param>
/// <param name="BaseHash">Hash of the bytes the edit started from: the <c>contentHash</c> of the working-tree read.</param>
public sealed record FileSaveRequest(string Content, string Encoding, bool HasByteOrderMark, string BaseHash);

/// <summary>A saved file.</summary>
/// <param name="ContentHash">Hash of the bytes written, the base of the next save.</param>
/// <param name="Size">Size in bytes.</param>
public sealed record FileSaveResult(string ContentHash, long Size);

/// <summary>
/// Saves a working-tree file edited in the diff viewer. The file is replaced atomically and keeps its permissions,
/// encoding, byte order mark and line endings: also in a file that mixes them, only the edited lines change.
/// It waits for the writes of Burl and of other git processes that may change files.
/// </summary>
public static class WorkingTreeFileWriter
{
    /// <param name="writer">Keeps the save apart from git's changes of files.</param>
    /// <param name="temp">Holds the texts while git compares them.</param>
    /// <param name="repository">A repository with a working tree.</param>
    /// <param name="path">The file.</param>
    /// <param name="request">The edited text and how to write it.</param>
    /// <param name="cancellationToken">Cancels the save until the file is replaced.</param>
    /// <exception cref="ArgumentException">The repository is bare, or the encoding is unknown or has no byte order mark.</exception>
    /// <exception cref="InvalidRepositoryPathException">The path is not allowed, or is not a regular file.</exception>
    /// <exception cref="FileChangedOnDiskException">The file changed or disappeared since the edit started.</exception>
    /// <exception cref="LossyEncodingException">The file has bytes that are not valid in the encoding, so a save would change them.</exception>
    /// <exception cref="UnrepresentableCharactersException">The encoding cannot represent some characters.</exception>
    /// <exception cref="ReadOnlyFileException">The file is read-only.</exception>
    /// <exception cref="RepositoryLockedException">Another git process holds the index, so it may be changing files.</exception>
    public static Task<FileSaveResult> SaveAsync(
        RepositoryWriter writer,
        SessionTempDirectory temp,
        RepositoryContext repository,
        string path,
        FileSaveRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(request);
        RemoteRepositoryReadOnlyException.ThrowIfRemote(repository);
        var workingTree = repository.WorkingTree ?? throw new ArgumentException("A bare repository has no working tree.");
        return writer.RunOnFilesAsync(repository, token => SaveAsync(temp, repository, workingTree, path, request, token), cancellationToken);
    }

    private static async Task<FileSaveResult> SaveAsync(
        SessionTempDirectory temp,
        RepositoryContext repository,
        string workingTree,
        string path,
        FileSaveRequest request,
        CancellationToken cancellationToken)
    {
        var location = RepositoryPath.ResolveInWorkingTree(workingTree, path);
        var encoding = TextDecoding.GetEncoding(request.Encoding, new RecordingEncoderFallback(), DecoderFallback.ReplacementFallback);
        var preamble = request.HasByteOrderMark ? encoding.GetPreamble() : [];
        if (request.HasByteOrderMark && preamble.Length == 0)
        {
            throw new ArgumentException($"The encoding '{request.Encoding}' has no byte order mark.");
        }

        var current = ReadUnchanged(path, location, request.BaseHash);
        if (!TextDecoding.RoundTrips(current, encoding))
        {
            throw new LossyEncodingException($"'{path}' has bytes that are not valid {encoding.WebName}; saving would replace them. Choose another encoding.");
        }

        var text = await WithLineEndingsOfAsync(temp, repository, Decode(current, encoding), request.Content, cancellationToken);
        var bytes = Encode(text, encoding, preamble);
        await ReplaceAsync(location, bytes, () => ReadUnchanged(path, location, request.BaseHash), cancellationToken);
        return new FileSaveResult(ContentHash.Of(bytes), bytes.Length);
    }

    /// <summary>Reads the file when it is still the one the edit started from.</summary>
    private static byte[] ReadUnchanged(string path, string location, string baseHash)
    {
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

        var current = File.ReadAllBytes(location);
        var currentHash = ContentHash.Of(current);
        return string.Equals(currentHash, baseHash, StringComparison.OrdinalIgnoreCase)
            ? current
            : throw new FileChangedOnDiskException($"'{path}' changed on disk after it was opened.") { CurrentHash = currentHash };
    }

    private static async Task<string> WithLineEndingsOfAsync(
        SessionTempDirectory temp,
        RepositoryContext repository,
        string original,
        string edited,
        CancellationToken cancellationToken)
    {
        if (!LineEndings.IsMixed(original))
        {
            return LineEndings.Normalize(edited, LineEndings.Dominant(original));
        }

        var changes = await TextComparer.CompareAsync(
            temp, repository.Runner, repository.CommandDirectory, repository.DiffAlgorithm, original, edited, WhitespaceMode.None, cancellationToken);
        return LineEndings.Restore(edited, original, changes.Hunks);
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

    /// <summary>
    /// Writes a temporary file next to the target, then swaps it in, so readers never see a partial file and nobody else
    /// can read a private one. <paramref name="ensureUnchanged"/> runs right before each swap: another program may have
    /// written the file meanwhile.
    /// </summary>
    private static async Task ReplaceAsync(string location, byte[] bytes, Action ensureUnchanged, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(location)!;
        var temporary = Path.Combine(directory, $".{Guid.NewGuid():N}.burl-save");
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

        var isSwapping = false;
        try
        {
            await using (var stream = new FileStream(temporary, options))
            {
                await stream.WriteAsync(bytes, cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            await FileReplacement.RunAsync(
                () =>
                {
                    if (!isSwapping || File.Exists(location))
                    {
                        ensureUnchanged();
                    }

                    if (!OperatingSystem.IsWindows())
                    {
                        File.SetUnixFileMode(temporary, File.GetUnixFileMode(location));
                    }

                    isSwapping = true;
                    SwapIn(temporary, location);
                },
                cancellationToken);
        }
        catch
        {
            if (!OperatingSystem.IsWindows() || !isSwapping || File.Exists(location))
            {
                File.Delete(temporary);
            }

            throw;
        }
    }

    /// <summary>
    /// ReplaceFile on Windows keeps the target's attributes and ACL, but can fail after it removed the target: then the
    /// temporary file is the only copy, and takes its place. On Unix this is rename(2).
    /// </summary>
    private static void SwapIn(string temporary, string location)
    {
        if (OperatingSystem.IsWindows() && !File.Exists(location))
        {
            File.Move(temporary, location);
            return;
        }

        File.Replace(temporary, location, destinationBackupFileName: null);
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
