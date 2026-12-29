using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Burl.Core.Storage;

/// <summary>What .NET does not offer for files on Windows.</summary>
internal static partial class WindowsFile
{
    public const uint DeleteAccess = 0x0001_0000;
    public const uint WriteAccess = 0x2;
    public const uint OpenLinkItself = 0x0020_0000;
    public const uint BackupSemantics = 0x0200_0000;
    public const uint ShareNothing = 0;
    public const uint ShareAll = 0x7;

    public const int AccessDenied = 5;
    public const int SharingViolation = 32;

    private const int InvalidFunction = 1;
    private const int EndOfFile = 38;
    private const int NotSupported = 50;
    private const int InvalidParameter = 87;
    private const int InsufficientBuffer = 122;

    private const uint CreateNew = 1;
    private const uint OpenExisting = 3;
    private const nint InvalidHandle = -1;

    /// <summary>The user or a program chose these; the mark for backups must stay on a changed file.</summary>
    private const FileAttributes KeptAttributes = FileAttributes.Hidden | FileAttributes.System | FileAttributes.NotContentIndexed;

    private const uint AccessRights = 0x4;
    private const uint PersistentRights = 0x8;
    private const ushort Inherited = 0x0400;
    private const ushort KeepInherited = 0x0100;
    private const int LongPath = 260;

    private const int RenameInformation = 22;
    private const int ReplaceExisting = 0x1;
    private const int PosixSemantics = 0x2;

    /// <summary>The error of opening an existing file.</summary>
    /// <returns>Zero when it opens.</returns>
    [SupportedOSPlatform("windows")]
    public static int ErrorOfOpening(string location, uint access, uint share, uint flags)
    {
        using var handle = CreateFile(Extended(location), access, share, 0, OpenExisting, flags, 0);
        return handle.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
    }

    /// <summary>Creates an empty file that the same users can decrypt as another one, if that one is encrypted.</summary>
    /// <param name="original">An existing file.</param>
    /// <param name="location">The new file.</param>
    /// <returns><see langword="false"/> when the other one is not encrypted; nothing is created then.</returns>
    /// <exception cref="IOException">Windows could not encrypt it.</exception>
    /// <exception cref="UnauthorizedAccessException">The user may not do it.</exception>
    [SupportedOSPlatform("windows")]
    public static bool TryCreateEncryptedLike(string original, string location)
    {
        if (!File.GetAttributes(original).HasFlag(FileAttributes.Encrypted))
        {
            return false;
        }

        var error = DuplicateEncryptionInfoFile(Extended(original), Extended(location), CreateNew, 0, 0);
        return error == 0 ? true : throw Failure(error, original);
    }

    /// <summary>
    /// Gives a new file what Windows stores beside the content of another one: the access rights first, so nobody can read
    /// more in it than in the original, then the further data streams, the attributes and the creation time.
    /// </summary>
    /// <param name="original">An existing file.</param>
    /// <param name="file">The new file, in the same directory. It stays empty.</param>
    /// <exception cref="IOException">Windows refused a step.</exception>
    /// <exception cref="UnauthorizedAccessException">The user may not do a step.</exception>
    [SupportedOSPlatform("windows")]
    public static void CopyProperties(string original, FileStream file)
    {
        if (AccessRightsOf(original) is { } rights && AccessRightsOf(file.Name) is { } inherited && !rights.AsSpan().SequenceEqual(inherited))
        {
            SetAccessRights(file.Name, rights);
        }

        foreach (var stream in FurtherStreamsOf(original))
        {
            using var source = new FileStream(original + stream, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var target = new FileStream(file.Name + stream, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            source.CopyTo(target);
        }

        var attributes = File.GetAttributes(file.SafeFileHandle);
        var kept = (attributes & ~KeptAttributes) | (File.GetAttributes(original) & KeptAttributes);
        if (kept != attributes)
        {
            File.SetAttributes(file.SafeFileHandle, kept);
        }

        try
        {
            File.SetCreationTimeUtc(file.SafeFileHandle, File.GetCreationTimeUtc(original));
        }
        catch (IOException)
        {
            // Not every file system stores it.
        }
    }

    /// <summary>
    /// Gives a file the name of another one that is open in programs that share the deletion; they go on with the old
    /// content. The name is never free on the disk, but a program that looks it up during the swap can find the old file
    /// gone. A plain rename does not have that flaw, but refuses an open file.
    /// </summary>
    /// <param name="replacement">The finished file.</param>
    /// <param name="location">The file it replaces, on the same volume.</param>
    /// <returns><see langword="false"/> when the version of Windows or the file system cannot do it; nothing has changed then.</returns>
    /// <exception cref="IOException">Windows refused it, for example because a program does not share the deletion.</exception>
    /// <exception cref="UnauthorizedAccessException">The user may not replace the file.</exception>
    [SupportedOSPlatform("windows")]
    public static bool TryReplaceOpen(string replacement, string location)
    {
        using var handle = CreateFile(Extended(replacement), DeleteAccess, ShareAll, 0, OpenExisting, OpenLinkItself, 0);
        if (handle.IsInvalid)
        {
            throw Failure(Marshal.GetLastPInvokeError(), replacement);
        }

        var information = RenameTo(Extended(location));
        if (SetFileInformationByHandle(handle, RenameInformation, information, information.Length))
        {
            return true;
        }

        var error = Marshal.GetLastPInvokeError();
        return error is InvalidFunction or NotSupported or InvalidParameter ? false : throw Failure(error, location);
    }

    /// <summary><c>FILE_RENAME_INFO</c>: the flags, a handle that is not used, the length of the name in bytes and the name.</summary>
    private static byte[] RenameTo(string name)
    {
        var lengthOffset = 2 * IntPtr.Size;
        var nameOffset = lengthOffset + sizeof(int);
        var length = Encoding.Unicode.GetByteCount(name);
        var information = new byte[nameOffset + length + sizeof(char)];
        BinaryPrimitives.WriteInt32LittleEndian(information, ReplaceExisting | PosixSemantics);
        BinaryPrimitives.WriteInt32LittleEndian(information.AsSpan(lengthOffset), length);
        Encoding.Unicode.GetBytes(name, information.AsSpan(nameOffset));
        return information;
    }

    /// <summary>The access rights as Windows stores them, inherited ones included.</summary>
    /// <returns><see langword="null"/> when the file system has none.</returns>
    private static byte[]? AccessRightsOf(string location)
    {
        var name = Extended(location);
        var rights = Array.Empty<byte>();
        while (!GetFileSecurity(name, AccessRights, rights, rights.Length, out var needed))
        {
            var error = Marshal.GetLastPInvokeError();
            switch (error)
            {
                case InsufficientBuffer:
                    rights = new byte[needed];
                    break;
                case InvalidFunction or NotSupported:
                    return null;
                default:
                    return StoresAccessRights(name) ? throw Failure(error, location) : null;
            }
        }

        return rights;
    }

    /// <summary>What the file system says about itself; in doubt it stores them.</summary>
    private static bool StoresAccessRights(string name)
    {
        using var handle = CreateFile(name, 0, ShareAll, 0, OpenExisting, OpenLinkItself, 0);
        return handle.IsInvalid || !GetVolumeInformation(handle, 0, 0, 0, 0, out var features, 0, 0) || (features & PersistentRights) != 0;
    }

    /// <summary>Windows drops the mark that the directory hands its rights on to the file, unless a second mark asks to keep it.</summary>
    [SupportedOSPlatform("windows")]
    private static void SetAccessRights(string location, byte[] rights)
    {
        var control = rights.AsSpan(sizeof(short));
        var marks = BinaryPrimitives.ReadUInt16LittleEndian(control);
        if ((marks & Inherited) != 0)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(control, (ushort)(marks | KeepInherited));
        }

        if (!SetFileSecurity(Extended(location), AccessRights, rights))
        {
            throw Failure(Marshal.GetLastPInvokeError(), location);
        }
    }

    /// <summary>The data streams beside the content, for example the mark of a downloaded file, as <c>:name</c>.</summary>
    [SupportedOSPlatform("windows")]
    private static List<string> FurtherStreamsOf(string location)
    {
        var streams = new List<string>();
        var search = FindFirstStream(Extended(location), 0, out var found, 0);
        if (search == InvalidHandle)
        {
            var error = Marshal.GetLastPInvokeError();
            return error is EndOfFile or InvalidFunction or NotSupported or InvalidParameter ? streams : throw Failure(error, location);
        }

        try
        {
            do
            {
                var name = found.Name;
                if (!name.StartsWith("::", StringComparison.Ordinal))
                {
                    streams.Add(name[..name.LastIndexOf(':')]);
                }
            }
            while (FindNextStream(search, out found));

            var error = Marshal.GetLastPInvokeError();
            return error == EndOfFile ? streams : throw Failure(error, location);
        }
        finally
        {
            FindClose(search);
        }
    }

    private static Exception Failure(int error, string location)
    {
        var message = $"{new Win32Exception(error).Message} : '{location}'";
        return error == AccessDenied ? new UnauthorizedAccessException(message) : new IOException(message, unchecked((int)0x8007_0000) | error);
    }

    /// <summary>Windows takes a long path only in this form.</summary>
    internal static string Extended(string location) =>
        location.Length < LongPath || location.StartsWith(@"\\?\", StringComparison.Ordinal) ? location
        : location.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + location[2..]
        : @"\\?\" + location;

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial SafeFileHandle CreateFile(
        string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial bool SetFileInformationByHandle(SafeFileHandle file, int kind, [In] byte[] information, int size);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeInformationByHandleW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial bool GetVolumeInformation(
        SafeFileHandle file, nint name, int nameLength, nint serialNumber, nint longestName, out uint features, nint fileSystem, int fileSystemLength);

    [LibraryImport("advapi32.dll", EntryPoint = "GetFileSecurityW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial bool GetFileSecurity(string name, uint information, [Out] byte[] descriptor, int length, out int needed);

    [LibraryImport("advapi32.dll", EntryPoint = "SetFileSecurityW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial bool SetFileSecurity(string name, uint information, [In] byte[] descriptor);

    [LibraryImport("advapi32.dll", EntryPoint = "DuplicateEncryptionInfoFile", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int DuplicateEncryptionInfoFile(string original, string location, uint disposition, uint attributes, nint security);

    [LibraryImport("kernel32.dll", EntryPoint = "FindFirstStreamW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint FindFirstStream(string name, int level, out StreamData found, uint flags);

    [LibraryImport("kernel32.dll", EntryPoint = "FindNextStreamW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial bool FindNextStream(nint search, out StreamData found);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial bool FindClose(nint search);

    /// <summary><c>WIN32_FIND_STREAM_DATA</c>: the size and the name as <c>:name:$DATA</c>, ended by a zero.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct StreamData
    {
        private const int LongestName = 260 + 36;

        private readonly long _size;
        private fixed char _name[LongestName];

        public readonly string Name
        {
            get
            {
                fixed (char* name = _name)
                {
                    return new string(name);
                }
            }
        }
    }
}
