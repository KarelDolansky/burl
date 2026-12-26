using System.Runtime.InteropServices;

namespace Burl.Core.Storage;

/// <summary>Tells how much a disk still takes.</summary>
public interface IFreeSpace
{
    /// <summary>The bytes that the user may still write below a directory.</summary>
    /// <param name="directory">An existing directory.</param>
    /// <returns><see langword="null"/> when the file system does not say.</returns>
    long? Below(string directory);
}

/// <summary>Asks the operating system. Quotas of the user count.</summary>
public sealed partial class FreeSpace : IFreeSpace
{
    public long? Below(string directory)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        if (OperatingSystem.IsWindows())
        {
            // DriveInfo knows only drive letters: no network folders and no disks mounted in a folder.
            return GetDiskFreeSpaceEx(Path.TrimEndingDirectorySeparator(directory) + "\\", out var available, out var total, out _) && total > 0
                ? (long)Math.Min(available, long.MaxValue)
                : null;
        }

        try
        {
            var drive = new DriveInfo(directory);
            return drive.TotalSize > 0 ? drive.AvailableFreeSpace : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial bool GetDiskFreeSpaceEx(string directory, out ulong availableToUser, out ulong total, out ulong free);
}
