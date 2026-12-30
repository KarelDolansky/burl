using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Burl.Core.Storage;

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
        var error = WindowsFile.ErrorOfOpening(
            location, WindowsFile.DeleteAccess | WindowsFile.WriteAccess, WindowsFile.ShareNothing, WindowsFile.OpenLinkItself);
        if (error == WindowsFile.AccessDenied)
        {
            if (Directory.Exists(location))
            {
                return false;
            }

            // git also deletes a read-only file and, with the backup privilege of an administrator, one that denies it.
            error = WindowsFile.ErrorOfOpening(
                location, WindowsFile.DeleteAccess, WindowsFile.ShareNothing, WindowsFile.OpenLinkItself | WindowsFile.BackupSemantics);
        }

        return error is WindowsFile.SharingViolation or WindowsFile.AccessDenied;
    }

    [LibraryImport("libc", EntryPoint = "access", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Access(string path, int mode);
}
