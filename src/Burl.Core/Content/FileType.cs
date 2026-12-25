using System.Runtime.InteropServices;

namespace Burl.Core.Content;

public enum FileKind
{
    Missing,
    Regular,
    Directory,
    SymbolicLink,

    /// <summary>A FIFO, socket or device, or a Windows reparse point that is not a symbolic link.</summary>
    Other,
}

/// <summary>
/// The type of a file without following a final symbolic link and without opening it (opening a FIFO blocks).
/// .NET reports FIFOs and devices as normal files on Linux, so there the type comes from <c>statx</c>.
/// </summary>
public static partial class FileType
{
    private const int CurrentDirectory = -100;
    private const int NoFollow = 0x100;
    private const uint TypeMask = 0x1;
    private const int ModeOffset = 28;
    private const int StatxSize = 256;
    private const int TypeBits = 0xF000;
    private const int RegularType = 0x8000;
    private const int DirectoryType = 0x4000;
    private const int LinkType = 0xA000;
    private const int NoEntry = 2;
    private const int NotDirectory = 20;
    private const int NameTooLong = 36;

    public static FileKind Of(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return OperatingSystem.IsLinux() ? OfLinux(path) : OfAttributes(path);
    }

    private static FileKind OfAttributes(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists && !Directory.Exists(path))
        {
            return info.LinkTarget is null ? FileKind.Missing : FileKind.SymbolicLink;
        }

        var attributes = info.Attributes;
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            return info.LinkTarget is null ? FileKind.Other : FileKind.SymbolicLink;
        }

        return attributes.HasFlag(FileAttributes.Directory) ? FileKind.Directory
            : attributes.HasFlag(FileAttributes.Device) ? FileKind.Other
            : FileKind.Regular;
    }

    private static FileKind OfLinux(string path)
    {
        var buffer = new byte[StatxSize];
        if (Statx(CurrentDirectory, path, NoFollow, TypeMask, buffer) != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            return error is NoEntry or NotDirectory or NameTooLong
                ? FileKind.Missing
                : throw new IOException($"Cannot read the type of '{path}' (errno {error}).");
        }

        return (BitConverter.ToUInt16(buffer, ModeOffset) & TypeBits) switch
        {
            RegularType => FileKind.Regular,
            DirectoryType => FileKind.Directory,
            LinkType => FileKind.SymbolicLink,
            _ => FileKind.Other,
        };
    }

    /// <summary>statx(2); <c>struct statx</c> has the same 256-byte layout on every Linux architecture.</summary>
    [LibraryImport("libc", EntryPoint = "statx", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Statx(int directory, string path, int flags, uint mask, [Out] byte[] buffer);
}
