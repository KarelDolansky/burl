using Burl.Core.Content;

namespace Burl.Core.Staging;

/// <summary>Kind, size and modification time of a file or link: git changes them when it writes the file, even with the same content.</summary>
internal readonly record struct FileStamp(FileKind Kind, long Length, DateTime Written)
{
    public static FileStamp Of(string location)
    {
        var kind = FileType.Of(location);
        var info = new FileInfo(location);
        var length = kind switch
        {
            FileKind.Missing or FileKind.Directory => 0,
            FileKind.SymbolicLink => info.LinkTarget?.Length ?? 0,
            _ => info.Exists ? info.Length : 0,
        };
        return new FileStamp(kind, length, info.LastWriteTimeUtc);
    }
}
