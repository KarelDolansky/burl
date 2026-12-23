using System.Buffers.Binary;
using Burl.Core.Files;

namespace Burl.Core.SharedIndexes;

/// <summary>The system whose git wrote an index.</summary>
public enum IndexOrigin
{
    /// <summary>There is no index, its first entry carries no file data, or another program than git wrote it.</summary>
    Unknown,
    Windows,
    Unix,
}

/// <summary>
/// Tells from the first entry of an index which system's git wrote it. Git on Windows records no device and no inode
/// and takes the creation time as the change time; elsewhere it records all of them.
/// </summary>
public static class IndexOriginReader
{
    /// <summary>The header (signature, version, number of entries) and the file data every entry of every version starts with.</summary>
    private const int Length = 52;

    public static async Task<IndexOrigin> ReadAsync(string gitDirectory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(gitDirectory);
        await using var stream = SharedFileReader.TryOpen(Path.Combine(gitDirectory, "index"));
        if (stream is null)
        {
            return IndexOrigin.Unknown;
        }

        var start = new byte[Length];
        var read = await stream.ReadAtLeastAsync(start, Length, throwOnEndOfStream: false, cancellationToken);
        return read < Length ? IndexOrigin.Unknown : Parse(start);
    }

    private static IndexOrigin Parse(ReadOnlySpan<byte> start)
    {
        if (!start.StartsWith("DIRC"u8) || Number(start, 8) == 0)
        {
            return IndexOrigin.Unknown;
        }

        var (changed, modified, device, inode) = (Number(start, 12), Number(start, 20), Number(start, 28), Number(start, 32));
        return (device, inode) switch
        {
            _ when changed == 0 || modified == 0 => IndexOrigin.Unknown,
            (0, 0) => IndexOrigin.Windows,
            ( > 0, > 0) => IndexOrigin.Unix,
            _ => IndexOrigin.Unknown,
        };
    }

    private static uint Number(ReadOnlySpan<byte> start, int offset) => BinaryPrimitives.ReadUInt32BigEndian(start[offset..]);
}
