using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using Burl.Core.Files;

namespace Burl.Core.Repositories;

/// <summary>
/// Tells whether the index of a working tree is whole. It ends with a checksum, which git writes but does not look at when
/// it reads: from an index that a power failure has cut off or filled with zeros, git takes the entries as far as they
/// go. The files of the others look deleted, and a commit would leave them out.
/// </summary>
/// <param name="gitDirectory">The git directory of the working tree.</param>
internal sealed class IndexFile(string gitDirectory)
{
    public const string Name = "index";

    private const string SharedPrefix = "sharedindex.";
    private const int BufferSize = 1024 * 1024;

    /// <summary>Signature, version and number of entries.</summary>
    private const int HeaderLength = 12;

    /// <summary>The times, owner, mode and size of a file, in front of its id.</summary>
    private const int StatLength = 40;
    private const int FlagsLength = 2;
    private const int ExtensionHeaderLength = 8;
    private const ushort HasMoreFlags = 0x4000;

    private static readonly int[] IdLengths = [SHA1.HashSizeInBytes, SHA256.HashSizeInBytes];

    private readonly string _file = Path.Combine(gitDirectory, Name);

    /// <summary>The last state that was found whole. git replaces the file each time.</summary>
    private Version? _whole;

    /// <summary>Reads the file unless it is the same as last time. One that is not there is an empty index.</summary>
    /// <exception cref="IndexDamagedException">The file is damaged.</exception>
    public async Task EnsureWholeAsync(CancellationToken cancellationToken)
    {
        if (await IsDamagedAsync(cancellationToken))
        {
            throw new IndexDamagedException();
        }
    }

    /// <summary>Whether the file is damaged; false also when another program does not let it be read.</summary>
    public async Task<bool> IsDamagedAsync(CancellationToken cancellationToken)
    {
        var version = Version.Of(_file);
        if (version is null || version == Volatile.Read(ref _whole))
        {
            return false;
        }

        try
        {
            if (!await IsWholeAsync(_file, cancellationToken) || !await HasWholeBaseAsync(cancellationToken))
            {
                return true;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        Volatile.Write(ref _whole, version);
        return false;
    }

    /// <summary>With <c>core.splitIndex</c> most entries are in another file, which the index names.</summary>
    private async Task<bool> HasWholeBaseAsync(CancellationToken cancellationToken)
    {
        if (!Directory.EnumerateFiles(gitDirectory, SharedPrefix + "*").Any())
        {
            return true;
        }

        using var content = await ReadAsync(_file, cancellationToken);
        if (content is null)
        {
            return true;
        }

        var bytes = content.GetBuffer().AsMemory(0, (int)content.Length);
        foreach (var length in IdLengths)
        {
            string? shared = null;
            if (IsWhole(bytes.Span, length, id => shared = id) && shared is not null)
            {
                var file = Path.Combine(gitDirectory, SharedPrefix + shared);
                return !File.Exists(file) || await IsWholeAsync(file, cancellationToken);
            }
        }

        return true;
    }

    private static async Task<bool> IsWholeAsync(string file, CancellationToken cancellationToken)
    {
        foreach (var length in IdLengths)
        {
            switch (await CompareChecksumAsync(file, length, cancellationToken))
            {
                case Checksum.Right:
                    return true;
                case Checksum.None:
                    using (var content = await ReadAsync(file, cancellationToken))
                    {
                        if (content is null || IsWhole(content.GetBuffer().AsSpan(0, (int)content.Length), length, onBase: null))
                        {
                            return true;
                        }
                    }

                    break;
            }
        }

        return false;
    }

    private static async Task<Checksum> CompareChecksumAsync(string file, int length, CancellationToken cancellationToken)
    {
        await using var stream = SharedFileReader.TryOpen(file);
        if (stream is null)
        {
            return Checksum.Right;
        }

        var left = stream.Length - length;
        if (left < HeaderLength)
        {
            return Checksum.Wrong;
        }

        using var hash = IncrementalHash.CreateHash(length == SHA1.HashSizeInBytes ? HashAlgorithmName.SHA1 : HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            while (left > 0)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(left, buffer.Length)), cancellationToken);
                if (read == 0)
                {
                    return Checksum.Wrong;
                }

                hash.AppendData(buffer, 0, read);
                left -= read;
            }

            var end = buffer.AsMemory(0, length);
            return await stream.ReadAtLeastAsync(end, length, throwOnEndOfStream: false, cancellationToken) < length ? Checksum.Wrong
                : end.Span.IndexOfAnyExcept((byte)0) < 0 ? Checksum.None
                : end.Span.SequenceEqual(hash.GetHashAndReset()) ? Checksum.Right
                : Checksum.Wrong;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static async Task<MemoryStream?> ReadAsync(string file, CancellationToken cancellationToken)
    {
        await using var stream = SharedFileReader.TryOpen(file);
        if (stream is null)
        {
            return null;
        }

        var content = new MemoryStream();
        await stream.CopyToAsync(content, cancellationToken);
        return content;
    }

    /// <summary>
    /// Whether all entries and extensions are there, up to the place of the checksum. With <c>index.skipHash</c> git
    /// writes zeros instead of it, and so does a power failure. Zeros in the content of an extension pass: git looks for the
    /// trees that one names, and makes them again when they are not there.
    /// </summary>
    /// <param name="content">The file.</param>
    /// <param name="idLength">The bytes of an id.</param>
    /// <param name="onBase">Gets the id of the shared index that the file belongs to.</param>
    private static bool IsWhole(ReadOnlySpan<byte> content, int idLength, Action<string>? onBase)
    {
        if (content.Length < HeaderLength + idLength || !content.StartsWith("DIRC"u8))
        {
            return false;
        }

        var version = BinaryPrimitives.ReadUInt32BigEndian(content[4..]);
        var count = BinaryPrimitives.ReadUInt32BigEndian(content[8..]);
        if (version is < 2 or > 4)
        {
            return false;
        }

        var end = content.Length - idLength;
        var position = HeaderLength;
        for (var entry = 0u; entry < count; entry++)
        {
            var next = EndOfEntry(content[..end], position, idLength, version);
            if (next < 0)
            {
                return false;
            }

            position = next;
        }

        while (position < end)
        {
            if (end - position < ExtensionHeaderLength || content.Slice(position, 4).ContainsAnyExcept(Letters))
            {
                return false;
            }

            var length = BinaryPrimitives.ReadUInt32BigEndian(content[(position + 4)..]);
            if (length > end - position - ExtensionHeaderLength)
            {
                return false;
            }

            var data = content.Slice(position + ExtensionHeaderLength, (int)length);
            if (content.Slice(position, 4).SequenceEqual("link"u8))
            {
                if (data.Length < idLength || data[..idLength].IndexOfAnyExcept((byte)0) < 0)
                {
                    return false;
                }

                onBase?.Invoke(Convert.ToHexStringLower(data[..idLength]));
            }

            position += ExtensionHeaderLength + (int)length;
        }

        return true;
    }

    private static readonly SearchValues<byte> Letters = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz"u8);

    /// <returns>Where the next entry starts; negative when this one is not whole.</returns>
    private static int EndOfEntry(ReadOnlySpan<byte> content, int start, int idLength, uint version)
    {
        var name = start + StatLength + idLength + FlagsLength;
        if (name > content.Length || content.Slice(start + StatLength, idLength).IndexOfAnyExcept((byte)0) < 0)
        {
            return -1;
        }

        if ((BinaryPrimitives.ReadUInt16BigEndian(content[(name - FlagsLength)..]) & HasMoreFlags) != 0)
        {
            name += FlagsLength;
        }

        if (version == 4)
        {
            // How much of the name before is dropped, seven bits in each byte, comes before the rest of the name.
            while (name < content.Length && (content[name] & 0x80) != 0)
            {
                name++;
            }

            name++;
        }

        var length = name < content.Length ? content[name..].IndexOf((byte)0) : -1;
        if (length < 0)
        {
            return -1;
        }

        // Up to version 3 one to eight zeros fill an entry up to a multiple of eight.
        var end = version == 4 ? name + length + 1 : start + ((name + length - start + 8) & ~7);
        return end <= content.Length ? end : -1;
    }

    private enum Checksum
    {
        Wrong,
        Right,

        /// <summary>Only zeros.</summary>
        None,
    }

    private sealed record Version(DateTime WrittenAt, long Length)
    {
        public static Version? Of(string file) => new FileInfo(file) is { Exists: true } info ? new Version(info.LastWriteTimeUtc, info.Length) : null;
    }
}

/// <summary>The index is damaged, so git does not know what is staged, or takes files for deleted.</summary>
/// <param name="inner">The command that has noticed it; <see langword="null"/> when the file itself tells.</param>
public sealed class IndexDamagedException(Exception? inner = null)
    : Exception(
        "The file 'index' of the repository, which holds what is staged, is damaged, as after a power failure, so git does not know what has changed. "
        + "Your files and commits are as they were. To go on, repair the repository, or run 'git read-tree HEAD' in the folder: it writes the file again and changes no others. What was staged is not staged then. "
        + "In a sparse checkout, run 'git sparse-checkout reapply' after it, or the files that are left out look deleted.",
        inner)
{
    /// <summary>What git says when it notices it itself (stable in the C locale).</summary>
    public static bool IsReported(string standardError)
    {
        ArgumentNullException.ThrowIfNull(standardError);
        return standardError.Contains("index file corrupt", StringComparison.Ordinal) || standardError.Contains(": index file smaller than expected", StringComparison.Ordinal);
    }
}
