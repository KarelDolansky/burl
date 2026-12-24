namespace Burl.Core.Watching;

/// <summary>Whether a file system tells this computer about every change of its files.</summary>
public static class ChangeNotifications
{
    /// <summary>
    /// Linux file systems on a disk or in memory. A network share, a folder of another system (WSL, a virtual machine)
    /// and most FUSE file systems report only what programs on this computer change, if anything.
    /// </summary>
    private static readonly HashSet<string> LocalFormats = new(StringComparer.Ordinal)
    {
        "bcachefs", "btrfs", "exfat", "ext2", "ext3", "ext4", "f2fs", "fuseblk", "jfs", "nilfs2", "ntfs", "ntfs3", "overlay", "ramfs",
        "reiserfs", "tmpfs", "vfat", "xfs", "zfs",
    };

    /// <summary>False when it is not certain.</summary>
    public static bool AreComplete(string directory)
    {
        ArgumentNullException.ThrowIfNull(directory);
        if (OperatingSystem.IsWindows() && directory.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            var drive = new DriveInfo(directory);
            return OperatingSystem.IsWindows()
                ? drive.DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Ram
                : LocalFormats.Contains(drive.DriveFormat);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }
}
