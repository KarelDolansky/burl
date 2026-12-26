using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Burl.Core.Storage;

/// <summary>Writes what the system still holds in memory to the disk, so that a power cut does not take it.</summary>
internal static partial class DiskFlush
{
    /// <summary>From this number of files on they are flushed together: one by one, 5,000 take 15 seconds on a fast disk.</summary>
    public const int ManyFiles = 50;

    private const int CloseOnExec = 0x80000;

    /// <summary>
    /// Linux file systems whose flush as a whole ends when everything is on the disk. The kernel reports success for the
    /// others too: for FUSE (<c>ntfs-3g</c>) it does not tell the program behind it, and for a network share not the server.
    /// </summary>
    private static readonly HashSet<string> FlushedAsAWhole = new(StringComparer.Ordinal)
    {
        "bcachefs", "btrfs", "ext3", "ext4", "f2fs", "overlay", "ramfs", "tmpfs", "xfs", "zfs",
    };

    /// <summary>Writes files to the disk, their names included.</summary>
    /// <param name="files">Existing files, no links.</param>
    /// <param name="cancellationToken">Cancels the wait for another program that holds a file.</param>
    /// <exception cref="IOException">The disk reported an error, or another program holds a file.</exception>
    public static async Task FilesAsync(IReadOnlyList<string> files, CancellationToken cancellationToken)
    {
        if (files.Count >= ManyFiles)
        {
            // Each directory can be on a file system of its own. What is on the disk already takes no time.
            string[] directories = [.. files.Select(file => Path.GetDirectoryName(file)!).Distinct(StringComparer.Ordinal)];
            if (directories.All(CanFlushAsAWhole))
            {
                foreach (var directory in directories)
                {
                    FileSystemOf(directory);
                }

                return;
            }
        }

        foreach (var file in files)
        {
            await FileReplacement.RunAsync(() => FlushFile(file), cancellationToken);
        }
    }

    /// <summary>
    /// Whether <see cref="FileSystemOf"/> writes everything there to the disk. False when it is not certain, and on
    /// Windows, where only an administrator may flush a whole volume.
    /// </summary>
    /// <param name="directory">An existing directory.</param>
    public static bool CanFlushAsAWhole(string directory)
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        try
        {
            return FlushedAsAWhole.Contains(new DriveInfo(directory).DriveFormat);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Writes everything that waits for the file system of <paramref name="directory"/>. Only on Linux.</summary>
    /// <param name="directory">An existing directory for which <see cref="CanFlushAsAWhole"/> is true.</param>
    /// <exception cref="IOException">The disk reported an error.</exception>
    public static void FileSystemOf(string directory)
    {
        using var handle = Open(directory, CloseOnExec);
        if (handle.IsInvalid || SyncFileSystem(handle) != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            throw new IOException($"Not everything could be written to the disk of '{directory}': {new Win32Exception(error).Message}.");
        }
    }

    private static void FlushFile(string file)
    {
        if (!OperatingSystem.IsWindows())
        {
            using var readable = File.OpenHandle(file, share: FileShare.ReadWrite | FileShare.Delete);
            RandomAccess.FlushToDisk(readable);
            return;
        }

        // Windows flushes a file only for those who may write it.
        var attributes = File.GetAttributes(file);
        var isReadOnly = attributes.HasFlag(FileAttributes.ReadOnly);
        if (isReadOnly)
        {
            File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
        }

        try
        {
            using var writable = File.OpenHandle(file, access: FileAccess.Write, share: FileShare.ReadWrite | FileShare.Delete);
            RandomAccess.FlushToDisk(writable);
        }
        finally
        {
            if (isReadOnly)
            {
                File.SetAttributes(file, attributes);
            }
        }
    }

    [LibraryImport("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial SafeFileHandle Open(string path, int flags);

    [LibraryImport("libc", EntryPoint = "syncfs", SetLastError = true)]
    private static partial int SyncFileSystem(SafeFileHandle file);
}
