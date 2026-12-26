using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Burl.Core.Writing;

/// <summary>
/// Files that git can neither delete nor replace now. Some commands find that out only when a part of their work is done.
/// On Windows these are files another program has open or the user may not delete, elsewhere files in a directory that the
/// user may not change.
/// </summary>
internal static partial class HeldFiles
{
    private const int WriteAndSearch = 0x2 | 0x1;
    private const int NotPermitted = 1;
    private const int NoEntry = 2;
    private const int AccessDenied = 13;
    private const int ReadOnlyFileSystem = 30;

    private const uint DeleteAccess = 0x0001_0000;
    private const uint WriteAccess = 0x2;
    private const uint OpenExisting = 3;
    private const uint OpenLinkItself = 0x0020_0000;
    private const uint BackupSemantics = 0x0200_0000;
    private const int WindowsAccessDenied = 5;
    private const int SharingViolation = 32;
    private const int LongPath = 260;
    private const int FirstWait = 10;
    private const int LastWait = 160;

    /// <param name="workingTree">The directory the paths are relative to.</param>
    /// <param name="paths">Files that a write will replace, delete or create.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <exception cref="FilesHeldException">Some of the files are held.</exception>
    public static async Task EnsureNoneAsync(string workingTree, IEnumerable<string> paths, CancellationToken cancellationToken)
    {
        paths = paths.Distinct(StringComparer.Ordinal);
        var held = OperatingSystem.IsWindows() ? await AmongOnWindowsAsync(workingTree, paths, cancellationToken) : InProtectedDirectories(workingTree, paths);
        if (held.Count > 0)
        {
            throw new FilesHeldException(held);
        }
    }

    private static List<string> InProtectedDirectories(string workingTree, IEnumerable<string> paths)
    {
        var isProtected = new Dictionary<string, bool>(StringComparer.Ordinal);
        return [.. paths.Where(IsInProtectedDirectory)];

        bool IsInProtectedDirectory(string path)
        {
            // With the slash at the end, a file in place of the directory is none that is protected.
            var directory = path[..(path.LastIndexOf('/') + 1)];
            if (!isProtected.TryGetValue(directory, out var found))
            {
                isProtected[directory] = found = Access(Path.Combine(workingTree, directory), WriteAndSearch) != 0 && Marshal.GetLastPInvokeError() switch
                {
                    NotPermitted or AccessDenied or ReadOnlyFileSystem => true,
                    NoEntry when directory.Length > 0 => IsInProtectedDirectory(directory[..^1]),
                    _ => false,
                };
            }

            return found;
        }
    }

    /// <summary>A virus scanner or an indexer opens a file only for a moment after it changed.</summary>
    [SupportedOSPlatform("windows")]
    private static async Task<List<string>> AmongOnWindowsAsync(string workingTree, IEnumerable<string> paths, CancellationToken cancellationToken)
    {
        var held = paths.Where(IsHeld).ToList();
        for (var wait = FirstWait; held.Count > 0 && wait <= LastWait; wait *= 2)
        {
            await Task.Delay(wait, cancellationToken);
            held.RemoveAll(path => !IsHeld(path));
        }

        return held;

        bool IsHeld(string path) => IsHeldOnWindows(Path.GetFullPath(Path.Combine(workingTree, path)));
    }

    /// <summary>
    /// Whether anyone has the file open or uses it as a program or library, or the user may not delete it. Not even a
    /// program that shares the deletion leaves room for the new file: before Windows 11 the name stays taken until it
    /// closes the old one.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static bool IsHeldOnWindows(string location)
    {
        var error = ErrorOfOpening(location, DeleteAccess | WriteAccess, OpenLinkItself);
        if (error == WindowsAccessDenied)
        {
            if (Directory.Exists(location))
            {
                return false;
            }

            // git also deletes a read-only file and, with the backup privilege of an administrator, one that denies it.
            error = ErrorOfOpening(location, DeleteAccess, OpenLinkItself | BackupSemantics);
        }

        return error is SharingViolation or WindowsAccessDenied;
    }

    [SupportedOSPlatform("windows")]
    private static int ErrorOfOpening(string location, uint access, uint flags)
    {
        using var handle = CreateFile(Extended(location), access, share: 0, 0, OpenExisting, flags, 0);
        return handle.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
    }

    /// <summary>Windows takes a long path only in this form.</summary>
    internal static string Extended(string location) =>
        location.Length < LongPath || location.StartsWith(@"\\?\", StringComparison.Ordinal) ? location
        : location.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + location[2..]
        : @"\\?\" + location;

    [LibraryImport("libc", EntryPoint = "access", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Access(string path, int mode);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(
        string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
}
