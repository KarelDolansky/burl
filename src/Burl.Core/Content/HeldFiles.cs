using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Burl.Core.Content;

/// <summary>
/// Files that git can neither delete nor replace now. Some commands find that out only when a part of their work is done.
/// On Windows these are files another program has open without sharing their deletion, elsewhere files in a directory
/// that the user may not change.
/// </summary>
internal static partial class HeldFiles
{
    private const int WriteAndSearch = 0x2 | 0x1;
    private const int NotPermitted = 1;
    private const int AccessDenied = 13;
    private const int ReadOnlyFileSystem = 30;

    private const uint DeleteAccess = 0x0001_0000;
    private const uint ShareAll = 0x7;
    private const uint OpenExisting = 3;
    private const uint OpenLinkItself = 0x0020_0000;
    private const int SharingViolation = 32;

    /// <param name="workingTree">The directory the paths are relative to.</param>
    /// <param name="paths">Files as git names them; one that does not exist is not held.</param>
    public static IReadOnlyList<string> Among(string workingTree, IEnumerable<string> paths)
    {
        if (OperatingSystem.IsWindows())
        {
            return OpenElsewhere(workingTree, paths);
        }

        var isProtected = new Dictionary<string, bool>(StringComparer.Ordinal);
        return [.. paths.Where(IsInProtectedDirectory)];

        bool IsInProtectedDirectory(string path)
        {
            // With the slash at the end, a file in place of the directory is none that is protected.
            var directory = path[..(path.LastIndexOf('/') + 1)];
            if (!isProtected.TryGetValue(directory, out var found))
            {
                isProtected[directory] = found = IsProtected(Path.Combine(workingTree, directory));
            }

            return found;
        }
    }

    private static bool IsProtected(string directory) =>
        Access(directory, WriteAndSearch) != 0 && Marshal.GetLastPInvokeError() is NotPermitted or AccessDenied or ReadOnlyFileSystem;

    [SupportedOSPlatform("windows")]
    private static List<string> OpenElsewhere(string workingTree, IEnumerable<string> paths)
    {
        var open = new List<string>();
        foreach (var path in paths)
        {
            using var handle = CreateFile(Path.Combine(workingTree, path.Replace('/', '\\')), DeleteAccess, ShareAll, 0, OpenExisting, OpenLinkItself, 0);
            if (handle.IsInvalid && Marshal.GetLastPInvokeError() == SharingViolation)
            {
                open.Add(path);
            }
        }

        return open;
    }

    [LibraryImport("libc", EntryPoint = "access", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Access(string path, int mode);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(
        string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
}
