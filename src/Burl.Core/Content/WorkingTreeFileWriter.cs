using System.Globalization;
using System.Runtime.Versioning;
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
    /// <summary>A virus scanner or an indexer has closed the file by then (<see cref="FileReplacement"/> waits between them).</summary>
    private const int AttemptsWhileOpen = 3;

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

        if (OperatingSystem.IsWindows() && !MayReplace(location))
        {
            throw new ReadOnlyFileException($"You do not have the right to change '{path}'.");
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
    /// can read a private one. <paramref name="ensureUnchanged"/> runs right before each step that needs the target: another
    /// program may have written or deleted it meanwhile.
    /// </summary>
    private static async Task ReplaceAsync(string location, byte[] bytes, Action ensureUnchanged, CancellationToken cancellationToken)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(location)!, $".{Guid.NewGuid():N}.burl-save");
        var target = location;
        try
        {
            FileStream? created = null;
            await FileReplacement.RunAsync(
                () =>
                {
                    ensureUnchanged();
                    target = WithNameOnDisk(location);
                    created = CreateTemporary(temporary, target);
                },
                cancellationToken);
            await using (created!)
            {
                await created!.WriteAsync(bytes, cancellationToken);
                created.Flush(flushToDisk: true);
            }
        }
        catch
        {
            await DiscardAsync(temporary);
            throw;
        }

        await SwapInAsync(temporary, target, ensureUnchanged, SwapIn, cancellationToken);
    }

    /// <summary>
    /// Swaps the temporary file in, or deletes it. A file system that deletes the target before it renames can fail in
    /// between: then the temporary file is the only copy, takes the free place, and is never deleted.
    /// </summary>
    /// <param name="temporary">The finished file.</param>
    /// <param name="location">The target.</param>
    /// <param name="ensureUnchanged">Throws when the target is not the one to replace.</param>
    /// <param name="swap">Renames the temporary file over the target; the last argument says that the target stays open.</param>
    /// <param name="cancellationToken">Cancels the wait for other programs.</param>
    internal static async Task SwapInAsync(
        string temporary, string location, Action ensureUnchanged, Action<string, string, bool> swap, CancellationToken cancellationToken)
    {
        var attempts = 0;
        var isDeletedBySwap = false;
        try
        {
            await FileReplacement.RunAsync(
                () =>
                {
                    if (IsLost())
                    {
                        File.Move(temporary, location);
                        return;
                    }

                    ensureUnchanged();
                    if (!OperatingSystem.IsWindows())
                    {
                        File.SetUnixFileMode(temporary, File.GetUnixFileMode(location));
                    }

                    try
                    {
                        swap(temporary, location, ++attempts > AttemptsWhileOpen);
                    }
                    catch when (IsGone(location))
                    {
                        isDeletedBySwap = true;
                        throw;
                    }
                },
                cancellationToken);
        }
        catch (Exception ex)
        {
            if (!IsLost())
            {
                await DiscardAsync(temporary);
                throw;
            }

            await PutInFreePlaceAsync(temporary, location, ex);
        }

        bool IsLost() => isDeletedBySwap && IsGone(location);
    }

    /// <summary>The name of a file that waits for its deletion is still there, but nobody can open it.</summary>
    private static bool IsGone(string location) =>
        OperatingSystem.IsWindows() && WindowsFile.ErrorOfOpening(location, access: 0, WindowsFile.ShareAll, WindowsFile.OpenLinkItself) != 0;

    private static async Task PutInFreePlaceAsync(string temporary, string location, Exception reason)
    {
        try
        {
            await FileReplacement.RunAsync(() => File.Move(temporary, location), CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException(
                $"'{Path.GetFileName(location)}' could not be replaced and may be missing now. Its new content is in '{Path.GetFileName(temporary)}' in the same folder.",
                reason);
        }
    }

    /// <summary>A program that still reads the file must not hide why the save failed.</summary>
    private static async Task DiscardAsync(string temporary)
    {
        try
        {
            await FileReplacement.RunAsync(() => File.Delete(temporary), CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// A new file next to the target that only the user can read, on Windows one with what the system stores beside the
    /// target's content. Nobody else can open that one before it is written, so no virus scanner gets in the way.
    /// </summary>
    /// <param name="temporary">The new file; what an attempt that failed halfway left there is deleted.</param>
    /// <param name="target">The file it will replace.</param>
    private static FileStream CreateTemporary(string temporary, string target)
    {
        File.Delete(temporary);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.Asynchronous };
        if (!OperatingSystem.IsWindows())
        {
            // .NET imitates the sharing with a lock after the creation: an exclusive one fails when a program already reads the file.
            options.Share = FileShare.ReadWrite | FileShare.Delete;
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            return new FileStream(temporary, options);
        }

        options.Share = FileShare.None;
        if (WindowsFile.TryCreateEncryptedLike(target, temporary))
        {
            options.Mode = FileMode.Open;
        }

        var stream = new FileStream(temporary, options);
        try
        {
            WindowsFile.CopyProperties(target, stream);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>Another program that has the file open does not count here: it may close it before the swap.</summary>
    [SupportedOSPlatform("windows")]
    private static bool MayReplace(string location) =>
        WindowsFile.ErrorOfOpening(
            location, WindowsFile.DeleteAccess | WindowsFile.WriteAccess, WindowsFile.ShareAll, WindowsFile.OpenLinkItself) != WindowsFile.AccessDenied;

    /// <summary>The path may have other upper and lower case letters than the file, and the swap would give them to it.</summary>
    private static string WithNameOnDisk(string location)
    {
        if (!OperatingSystem.IsWindows())
        {
            return location;
        }

        var name = Path.GetFileName(location);
        var directory = Path.GetDirectoryName(location)!;
        var names = Directory.EnumerateFiles(directory, name, new EnumerationOptions { AttributesToSkip = FileAttributes.None, MatchCasing = MatchCasing.CaseInsensitive })
            .Select(file => Path.GetFileName(file))
            .ToList();
        return names.Count == 1 ? Path.Combine(directory, names[0]) : location;
    }

    /// <summary>
    /// A rename that replaces the target, so that its name leads to the old or the new file at any moment. Windows refuses
    /// it while the target is open, also in a program that shares the deletion. For one that keeps the file open there is
    /// a rename that works, but whoever opens the file at the same moment may find none.
    /// </summary>
    private static void SwapIn(string temporary, string location, bool isKeptOpen)
    {
        try
        {
            File.Move(temporary, location, overwrite: true);
        }
        catch (Exception ex) when (OperatingSystem.IsWindows() && isKeptOpen && ex is IOException or UnauthorizedAccessException)
        {
            if (!WindowsFile.TryReplaceOpen(temporary, location))
            {
                throw new IOException($"'{Path.GetFileName(location)}' cannot be replaced, probably because another program has it open.", ex);
            }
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
