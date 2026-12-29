using System.Buffers;
using System.Buffers.Text;
using System.Collections.Frozen;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Burl.Core.Storage;

namespace Burl.Core.Writing;

/// <summary>
/// Finds the objects of a repository whose files are damaged. git leaves it to the system when objects reach the disk
/// (<c>core.fsync</c>), so after a power failure a file can be empty, full of zeros or only half written. git takes such an
/// object for stored as long as its file is there: it does not write the content again and reports nothing, so a new commit
/// or stash lacks it, and the file it came from is the only copy until the next switch deletes that. So nothing is stored
/// beside them.
/// </summary>
/// <param name="commonDirectory">The directory with the objects.</param>
internal sealed class LooseObjects(string commonDirectory)
{
    /// <summary>The directory with the objects in the common directory.</summary>
    public const string DirectoryName = "objects";

    /// <summary>The objects that are read before something is stored. Damaged ones are among the last written.</summary>
    private const int MaxRead = 1000;

    private const long MaxReadBytes = 256 * 1024 * 1024;
    private const int BufferSize = 64 * 1024;

    /// <summary>The type of an object and its size, up to a zero.</summary>
    private const int MaxHeaderLength = 32;

    /// <summary>The commands that store contents, trees or commits.</summary>
    private static readonly FrozenSet<string> Commands = FrozenSet.Create(
        StringComparer.Ordinal, "add", "apply", "cherry-pick", "commit", "commit-tree", "hash-object", "merge", "rebase", "revert", "stash", "write-tree");

    private static readonly EnumerationOptions Everything = new() { AttributesToSkip = 0 };

    /// <summary>The directories without a damaged object, with the time when a file was added or deleted last.</summary>
    private readonly Dictionary<string, DateTime> _checked = new(StringComparer.Ordinal);

    /// <summary>Whether an object has a file of its own, so that it is not only in a pack or nowhere.</summary>
    public bool Contains(string objectId) => File.Exists(LocationOf(objectId));

    /// <summary>Reads the files of the objects that have one.</summary>
    /// <returns>The ids of the damaged ones.</returns>
    public Task<HashSet<string>> FindDamagedAsync(IEnumerable<string> objectIds, CancellationToken cancellationToken) =>
        Task.Run(
            () => objectIds.Distinct(StringComparer.Ordinal).AsParallel().WithCancellation(cancellationToken).Where(id => IsDamaged(LocationOf(id))).ToHashSet(StringComparer.Ordinal),
            cancellationToken);

    /// <summary>Call it before a command. It looks only at directories that changed since the last call.</summary>
    /// <param name="arguments">The command.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="DamagedObjectsException">The command stores something, and there are damaged objects.</exception>
    public async Task EnsureNoneDamagedAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        if (!Commands.Contains(arguments[0]) || arguments is ["stash", "drop" or "store", ..] or [_, "--abort" or "--quit", ..])
        {
            return;
        }

        if (await Task.Run(() => FindAmongLast(cancellationToken), cancellationToken) is { Count: > 0 } damaged)
        {
            throw new DamagedObjectsException(commonDirectory, damaged);
        }
    }

    /// <summary>Reads the files of all objects and compares each with its id.</summary>
    /// <returns>The damaged ones, and the last directories that were written.</returns>
    public Task<LooseObjectScan> ScanAsync(CancellationToken cancellationToken) => Task.Run(() => Scan(cancellationToken), cancellationToken);

    /// <summary>Whether an object has a file of its own that is not what its id says.</summary>
    public bool HasDamagedFile(string objectId) => Read(LocationOf(objectId), objectId) is { IsWhole: false };

    /// <summary>Whether the file of an object is what its id says; <see langword="null"/> when there is none that can be read.</summary>
    /// <param name="directory">A directory with objects, also of another repository.</param>
    /// <param name="objectId">The id.</param>
    public static bool? IsWholeIn(string directory, string objectId) => Read(LocationIn(directory, objectId), objectId)?.IsWhole;

    /// <summary>The bytes of the file of an object; 0 when there is none.</summary>
    /// <param name="directory">A directory with objects, also of another repository.</param>
    /// <param name="objectId">The id.</param>
    public static long LengthIn(string directory, string objectId) => new FileInfo(LocationIn(directory, objectId)) is { Exists: true } file ? file.Length : 0;

    /// <summary>
    /// Reads a damaged file that has the whole content all the same: only what comes after it can be wrong then, such as the
    /// checksum of the compression.
    /// </summary>
    /// <param name="location">The file.</param>
    /// <param name="objectId">The id that the content must have.</param>
    /// <param name="target">Gets the object as its id is made: the type, the size, a zero and the content. Also when it is not whole.</param>
    /// <returns>What it begins with; <see langword="null"/> when the content is not all there.</returns>
    public static ObjectHeader? Unpack(string location, string objectId, Stream target)
    {
        using var file = Open(location);
        if (!HasCompressedData(file))
        {
            return null;
        }

        using var data = new DeflateStream(file, CompressionMode.Decompress);
        using var hash = FileObjectId.CreateHash(objectId.Length);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            var read = data.ReadAtLeast(buffer, MaxHeaderLength, throwOnEndOfStream: false);
            if (ObjectHeader.Parse(buffer.AsSpan(0, read)) is not { } header)
            {
                return null;
            }

            for (var left = header.Length + header.Size - read; read > 0; left -= read)
            {
                hash.AppendData(buffer, 0, read);
                target.Write(buffer, 0, read);
                read = left > 0 ? data.Read(buffer, 0, (int)Math.Min(buffer.Length, left)) : 0;
            }

            return Convert.ToHexStringLower(hash.GetHashAndReset()) == objectId ? header : null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// Writes the file of a damaged object again that has the whole content. git would not do it as long as the damaged one is
    /// there, and this way the object is never away. git itself deletes a file with the temporary name when it is left over.
    /// </summary>
    /// <returns>False when the content is not there any more; the file stays as it is then.</returns>
    /// <exception cref="IOException">The file cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The file cannot be written.</exception>
    public static async Task<bool> RewriteAsync(DamagedObject damaged, CancellationToken cancellationToken)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(damaged.Location)!, $"tmp_obj_{Guid.NewGuid():N}");
        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await using (var data = new ZLibStream(file, CompressionLevel.Optimal, leaveOpen: true))
                {
                    if (Unpack(damaged.Location, damaged.Id, data) is null)
                    {
                        return false;
                    }
                }

                file.Flush(flushToDisk: true);
            }

            if (Read(temporary, damaged.Id) is not { IsWhole: true })
            {
                return false;
            }

            await FileReplacement.RunAsync(() => Replace(temporary, damaged.Location), cancellationToken);
        }
        finally
        {
            File.Delete(temporary);
        }

        await DiskFlush.FilesAsync([damaged.Location], CancellationToken.None);
        return true;
    }

    /// <summary>Objects are read-only. On Windows that also stops their owner from replacing them, elsewhere only the directory counts.</summary>
    private static void Replace(string temporary, string location)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(temporary, File.GetUnixFileMode(location));
            File.Move(temporary, location, overwrite: true);
            return;
        }

        File.SetAttributes(location, FileAttributes.Normal);
        File.Move(temporary, location, overwrite: true);
        File.SetAttributes(location, FileAttributes.ReadOnly);
    }

    private LooseObjectScan Scan(CancellationToken cancellationToken)
    {
        var read = new DirectoryInfo(Path.Combine(commonDirectory, DirectoryName)).EnumerateDirectories("*", Everything)
            .Where(directory => IsObjectName(directory.Name, 2))
            .AsParallel()
            .WithCancellation(cancellationToken)
            .SelectMany(FilesIn)
            .Distinct()
            .Select(file => (File: file, Content: Read(file.Location, file.Id)))
            .ToList();
        return new LooseObjectScan(
            [
                .. read.Where(entry => entry.Content is { IsWhole: false })
                    .Select(entry => new DamagedObject(entry.File.Id, entry.File.Location, entry.File.Length, WholeTypeOf(entry.File)))
                    .OrderBy(damaged => damaged.Id, StringComparer.Ordinal),
            ],
            [.. read.Where(entry => entry.Content is { IsWhole: true, Type: "tree" }).OrderByDescending(entry => entry.File.WrittenAt).Take(MaxRead).Select(entry => entry.File.Id)]);
    }

    private static string? WholeTypeOf(ObjectFile file)
    {
        try
        {
            return Unpack(file.Location, file.Id, Stream.Null)?.Type;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private string LocationOf(string objectId) => LocationIn(Path.Combine(commonDirectory, DirectoryName), objectId);

    private static string LocationIn(string directory, string objectId) => Path.Combine(directory, objectId[..2], objectId[2..]);

    /// <summary>The paths of the damaged files, relative to the common directory.</summary>
    private List<string> FindAmongLast(CancellationToken cancellationToken)
    {
        var changed = new DirectoryInfo(Path.Combine(commonDirectory, DirectoryName)).EnumerateDirectories("*", Everything)
            .Where(directory => IsObjectName(directory.Name, 2))
            .Select(directory => (Directory: directory, ChangedAt: directory.LastWriteTimeUtc))
            .Where(directory => !_checked.TryGetValue(directory.Directory.Name, out var before) || before != directory.ChangedAt)
            .ToList();
        var files = changed.AsParallel().WithCancellation(cancellationToken).SelectMany(directory => FilesIn(directory.Directory)).Distinct().ToList();
        var damaged = files.Where(file => file.Length == 0)
            .Concat(LastOf(files).AsParallel().WithCancellation(cancellationToken).Where(file => IsDamaged(file.Location)))
            .ToList();
        var directories = damaged.Select(file => file.Id[..2]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (directory, changedAt) in changed.Where(entry => !directories.Contains(entry.Directory.Name)))
        {
            _checked[directory.Name] = changedAt;
        }

        return [.. damaged.Select(file => $"{DirectoryName}/{file.Id[..2]}/{file.Id[2..]}").Order(StringComparer.Ordinal)];
    }

    private static List<ObjectFile> LastOf(List<ObjectFile> files)
    {
        var last = new List<ObjectFile>();
        var bytes = 0L;
        foreach (var file in files.Where(file => file.Length > 0).OrderByDescending(file => file.WrittenAt).Take(MaxRead))
        {
            bytes += file.Length;
            if (bytes > MaxReadBytes)
            {
                break;
            }

            last.Add(file);
        }

        return last;
    }

    private static bool IsObjectName(string name, params ReadOnlySpan<int> lengths) => lengths.Contains(name.Length) && name.All(char.IsAsciiHexDigit);

    /// <summary>
    /// The objects of a directory. git may delete them meanwhile, and the directory with the last one. It looks for names in
    /// lower case, so one in upper case is an object only on a disk that does not tell the case of letters apart.
    /// </summary>
    private List<ObjectFile> FilesIn(DirectoryInfo directory)
    {
        var files = new List<ObjectFile>();
        try
        {
            foreach (var file in directory.EnumerateFiles("*", Everything).Where(file => IsObjectName(file.Name, 38, 62)))
            {
                var name = directory.Name + file.Name;
                var id = name.ToLowerInvariant();
                var read = id == name ? file : new FileInfo(LocationOf(id));
                if (read.Exists)
                {
                    files.Add(new ObjectFile(id, read.FullName, read.Length, read.LastWriteTimeUtc));
                }
            }
        }
        catch (DirectoryNotFoundException)
        {
            // It had no objects any more.
        }

        return files;
    }

    /// <summary>False also when the file is gone or another program does not let it be read.</summary>
    private static bool IsDamaged(string location) => Read(location, objectId: null) is { IsWhole: false };

    /// <param name="location">The file.</param>
    /// <param name="objectId">What the content must be, or <see langword="null"/> to compare only its length.</param>
    /// <returns><see langword="null"/> when the file is gone or another program does not let it be read.</returns>
    private static ObjectContent? Read(string location, string? objectId)
    {
        try
        {
            using var file = Open(location);
            return Read(file, objectId);
        }
        catch (InvalidDataException)
        {
            return ObjectContent.Damaged;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static FileStream Open(string location) =>
        new(location, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0, FileOptions.SequentialScan);

    /// <summary>Whether a file begins as zlib data does. The data comes next then.</summary>
    private static bool HasCompressedData(FileStream file)
    {
        Span<byte> start = stackalloc byte[2];
        return file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) == start.Length && IsCompressed(start);
    }

    private static bool IsCompressed(ReadOnlySpan<byte> start) => (start[0] & 0x8F) == 8 && ((start[0] << 8) | start[1]) % 31 == 0;

    /// <summary>Whether the content is as long as the object says it is; its checksum is verified on the way.</summary>
    private static ObjectContent Read(FileStream file, string? objectId)
    {
        Span<byte> start = stackalloc byte[2];
        if (file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) < start.Length || start[0] == 0)
        {
            return ObjectContent.Damaged;
        }

        // Without the id only what is zlib data can be judged.
        if (!IsCompressed(start))
        {
            return new ObjectContent(IsWhole: objectId is null, Type: null);
        }

        file.Position = 0;
        using var compressed = new CompressedFile(file);
        using var data = new ZLibStream(compressed, CompressionMode.Decompress, leaveOpen: true);
        using var hash = objectId is null ? null : FileObjectId.CreateHash(objectId.Length);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            var read = data.ReadAtLeast(buffer, MaxHeaderLength, throwOnEndOfStream: false);
            if (ObjectHeader.Parse(buffer.AsSpan(0, read)) is not { } header)
            {
                return ObjectContent.Damaged;
            }

            hash?.AppendData(buffer, 0, read);
            var length = (long)read - header.Length;
            while ((read = data.Read(buffer)) > 0)
            {
                hash?.AppendData(buffer, 0, read);
                length += read;
            }

            return new ObjectContent(length == header.Size && compressed.EndsWithItsData && (hash is null || Convert.ToHexStringLower(hash.GetHashAndReset()) == objectId), header.Type);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <param name="IsWhole">Whether it is what it says.</param>
    /// <param name="Type">The type of the object, if that can be read.</param>
    private sealed record ObjectContent(bool IsWhole, string? Type)
    {
        public static ObjectContent Damaged { get; } = new(IsWhole: false, Type: null);
    }

    private sealed record ObjectFile(string Id, string Location, long Length, DateTime WrittenAt);

    /// <summary>
    /// Knows whether the file ends where the compressed data does. git reads no object with something after its end or with a
    /// part of the checksum missing, and <see cref="ZLibStream"/> reports neither. It reads more than it needs, so the last byte
    /// is given only when it is asked for alone.
    /// </summary>
    private sealed class CompressedFile(FileStream file) : Stream
    {
        private readonly long _last = file.Length - 1;
        private bool _wantedMore;

        /// <summary>Call it when all data was read.</summary>
        public bool EndsWithItsData => !_wantedMore && file.Position == file.Length;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(Span<byte> buffer)
        {
            var beforeLast = _last - file.Position;
            var read = file.Read(beforeLast > 0 && beforeLast < buffer.Length ? buffer[..(int)beforeLast] : buffer);
            _wantedMore |= read == 0 && buffer.Length > 0;
            return read;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>What an object begins with: its type and size, up to a zero.</summary>
/// <param name="Type">The type.</param>
/// <param name="Size">The bytes of the content.</param>
/// <param name="Length">The bytes before the content.</param>
internal sealed record ObjectHeader(string Type, long Size, int Length)
{
    /// <returns><see langword="null"/> when it is none.</returns>
    public static ObjectHeader? Parse(ReadOnlySpan<byte> start)
    {
        var end = start.IndexOf((byte)0);
        var space = start.IndexOf((byte)' ');
        return end >= 0 && space >= 0 && space < end && Utf8Parser.TryParse(start[(space + 1)..end], out long size, out _)
            ? new ObjectHeader(Encoding.ASCII.GetString(start[..space]), size, end + 1)
            : null;
    }
}

/// <summary>An object whose file is not what its name says.</summary>
/// <param name="Id">The id.</param>
/// <param name="Location">The file.</param>
/// <param name="Length">Its length.</param>
/// <param name="WholeType">The type, when the file has the whole content all the same.</param>
internal sealed record DamagedObject(string Id, string Location, long Length, string? WholeType);

/// <summary>What the files of the objects say.</summary>
/// <param name="Damaged">The damaged ones.</param>
/// <param name="LastDirectories">The ids of the directories written last, newest first.</param>
internal sealed record LooseObjectScan(IReadOnlyList<DamagedObject> Damaged, IReadOnlyList<string> LastDirectories);

/// <summary>Object files of the repository are damaged, and git would take their contents for stored; nothing was done.</summary>
public sealed partial class DamagedObjectsException(string commonDirectory, IReadOnlyList<string> paths)
    : Exception($"Nothing was done: {(paths.Count == 1 ? "an object of this repository is damaged" : $"{paths.Count} objects of this repository are damaged")}, as after a power failure. git takes {(paths.Count == 1 ? "it" : "them")} for stored and would not store the same content again, so your work could get lost. Choose Repair, or move {FilesInTheWayException.Name(paths)} out of '{commonDirectory}'. If something is staged, unstage it and stage it again.")
{
    /// <summary>What git says when it reads one (stable in the C locale).</summary>
    public static bool IsReported(string standardError)
    {
        ArgumentNullException.ThrowIfNull(standardError);
        return DamagedObjectLine().IsMatch(standardError);
    }

    /// <summary>The files, relative to the directory that the worktrees share.</summary>
    public IReadOnlyList<string> Paths => paths;

    [GeneratedRegex(@"^(error: object file .+ is empty|error: unable to unpack [0-9a-f]{40,} header|fatal: loose object [0-9a-f]{40,} \(stored in .+\) is corrupt)\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex DamagedObjectLine();
}
