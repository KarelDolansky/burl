using System.Buffers;
using System.Buffers.Text;
using System.Collections.Frozen;
using System.IO.Compression;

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

    private string LocationOf(string objectId) => Path.Combine(commonDirectory, DirectoryName, objectId[..2], objectId[2..]);

    /// <summary>The paths of the damaged files, relative to the common directory.</summary>
    private List<string> FindAmongLast(CancellationToken cancellationToken)
    {
        var changed = new DirectoryInfo(Path.Combine(commonDirectory, DirectoryName)).EnumerateDirectories("*", Everything)
            .Where(directory => IsObjectName(directory.Name, 2))
            .Select(directory => (Directory: directory, ChangedAt: directory.LastWriteTimeUtc))
            .Where(directory => !_checked.TryGetValue(directory.Directory.Name, out var before) || before != directory.ChangedAt)
            .ToList();
        var files = changed.AsParallel().WithCancellation(cancellationToken).SelectMany(directory => FilesIn(directory.Directory)).ToList();
        var damaged = files.Where(file => file.Length == 0)
            .Concat(LastOf(files).AsParallel().WithCancellation(cancellationToken).Where(file => IsDamaged(file.Location)))
            .ToList();
        var directories = damaged.Select(file => file.Directory).ToHashSet(StringComparer.Ordinal);
        foreach (var (directory, changedAt) in changed.Where(entry => !directories.Contains(entry.Directory.Name)))
        {
            _checked[directory.Name] = changedAt;
        }

        return [.. damaged.Select(file => $"{DirectoryName}/{file.Directory}/{Path.GetFileName(file.Location)}").Order(StringComparer.Ordinal)];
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

    /// <summary>The objects of a directory. git may delete them meanwhile, and the directory with the last one.</summary>
    private static List<ObjectFile> FilesIn(DirectoryInfo directory)
    {
        var files = new List<ObjectFile>();
        try
        {
            foreach (var file in directory.EnumerateFiles("*", Everything).Where(file => IsObjectName(file.Name, 38, 62)))
            {
                if (file.Exists)
                {
                    files.Add(new ObjectFile(directory.Name, file.FullName, file.Length, file.LastWriteTimeUtc));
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
    private static bool IsDamaged(string location)
    {
        try
        {
            using var file = new FileStream(location, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0, FileOptions.SequentialScan);
            return !IsComplete(file);
        }
        catch (InvalidDataException)
        {
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Whether the content is as long as the object says it is; its checksum is verified on the way.</summary>
    private static bool IsComplete(FileStream file)
    {
        Span<byte> start = stackalloc byte[2];
        if (file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) < start.Length || start[0] == 0)
        {
            return false;
        }

        // Only what is zlib data can be judged here.
        if ((start[0] & 0x8F) != 8 || ((start[0] << 8) | start[1]) % 31 != 0)
        {
            return true;
        }

        file.Position = 0;
        using var data = new ZLibStream(file, CompressionMode.Decompress);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            var read = data.ReadAtLeast(buffer, MaxHeaderLength, throwOnEndOfStream: false);
            var header = buffer.AsSpan(0, read);
            var end = header.IndexOf((byte)0);
            if (end < 0 || !Utf8Parser.TryParse(header[(header.IndexOf((byte)' ') + 1)..end], out long size, out _))
            {
                return false;
            }

            var length = (long)read - end - 1;
            while ((read = data.Read(buffer)) > 0)
            {
                length += read;
            }

            return length == size;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private sealed record ObjectFile(string Directory, string Location, long Length, DateTime WrittenAt);
}

/// <summary>Object files of the repository are damaged, and git would take their contents for stored; nothing was done.</summary>
public sealed class DamagedObjectsException(string commonDirectory, IReadOnlyList<string> paths)
    : Exception($"Nothing was done: {(paths.Count == 1 ? "an object of this repository is damaged" : $"{paths.Count} objects of this repository are damaged")}, as after a power failure. git takes {(paths.Count == 1 ? "it" : "them")} for stored and would not store the same content again, so your work could get lost. Move {FilesInTheWayException.Name(paths)} out of '{commonDirectory}'. If something is staged, unstage it and stage it again.")
{
    /// <summary>The files, relative to the directory that the worktrees share.</summary>
    public IReadOnlyList<string> Paths => paths;
}
