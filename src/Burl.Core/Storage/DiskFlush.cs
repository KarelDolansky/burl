using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Burl.Core.Storage;

/// <summary>Writes what the system still holds in memory to the disk, so that a power cut does not take it.</summary>
internal static partial class DiskFlush
{
    /// <summary>From this number of files on they are flushed together: one by one, 5,000 take 15 seconds on a fast disk.</summary>
    public const int ManyFiles = 50;

    /// <summary>Writes files to the disk, their names included.</summary>
    /// <param name="files">Existing files, no links.</param>
    /// <param name="cancellationToken">Cancels the wait for another program that holds a file.</param>
    /// <exception cref="IOException">The disk reported an error, or another program holds a file.</exception>
    public static async Task FilesAsync(IReadOnlyList<string> files, CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsLinux() && files.Count >= ManyFiles)
        {
            FileSystemOf(files[0]);
            return;
        }

        foreach (var file in files)
        {
            await FileReplacement.RunAsync(() => FlushFile(file), cancellationToken);
        }
    }

    /// <summary>
    /// Writes everything that waits for the file system of <paramref name="file"/>. Only on Linux; elsewhere it does nothing.
    /// </summary>
    /// <param name="file">An existing file.</param>
    /// <exception cref="IOException">The disk reported an error.</exception>
    public static void FileSystemOf(string file)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var handle = File.OpenHandle(file, share: FileShare.ReadWrite | FileShare.Delete);
        if (SyncFileSystem(handle) != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            throw new IOException($"Not everything could be written to the disk of '{file}': {new Win32Exception(error).Message}.");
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

    [LibraryImport("libc", EntryPoint = "syncfs", SetLastError = true)]
    private static partial int SyncFileSystem(SafeFileHandle file);
}
