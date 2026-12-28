using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Burl.Testing;

/// <summary>
/// The index of a repository as git of the other system writes it: git on Windows records no device, inode and owner,
/// git elsewhere does, and the two see different change times of the same file.
/// </summary>
public static class ForeignIndex
{
    private const uint ChangeTime = 1_600_000_000;

    /// <summary>The inode the other system's git records.</summary>
    public static uint Inode => OperatingSystem.IsWindows() ? 987_654u : 0u;

    /// <summary>Rewrites the file data of every entry, and the checksum at the end.</summary>
    public static void Write(TestRepository repository)
    {
        var path = PathOf(repository);
        var index = File.ReadAllBytes(path);
        var isWindows = OperatingSystem.IsWindows();
        foreach (var (offset, _) in Entries(index))
        {
            Set(index, offset, ChangeTime);
            Set(index, offset + 16, isWindows ? 53u : 0u);
            Set(index, offset + 20, Inode);
            Set(index, offset + 28, isWindows ? 1000u : 0u);
            Set(index, offset + 32, isWindows ? 1000u : 0u);
        }

        var end = index.Length - (TestRepository.IdLength / 2);
        CryptographicOperations.HashData(TestRepository.IdLength == 64 ? HashAlgorithmName.SHA256 : HashAlgorithmName.SHA1, index.AsSpan(0, end)).CopyTo(index, end);
        File.WriteAllBytes(path, index);
    }

    /// <summary>The recorded inode of each path.</summary>
    public static IReadOnlyDictionary<string, uint> Inodes(TestRepository repository)
    {
        var index = File.ReadAllBytes(PathOf(repository));
        return Entries(index).ToDictionary(entry => entry.Name, entry => Get(index, entry.Offset + 20));
    }

    public static string PathOf(TestRepository repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return Path.Combine(repository.GitDirectory, "index");
    }

    /// <summary>The entries of an index of version 2: file data, id and flags, the name, and 1 to 8 zero bytes up to a multiple of 8.</summary>
    private static List<(int Offset, string Name)> Entries(byte[] index)
    {
        if (Get(index, 4) != 2)
        {
            throw new InvalidOperationException("The index is not of version 2.");
        }

        var entries = new List<(int Offset, string Name)>();
        var offset = 12;
        var header = 40 + (TestRepository.IdLength / 2) + 2;
        for (var i = 0; i < Get(index, 8); i++)
        {
            var length = Array.IndexOf(index, (byte)0, offset + header) - offset;
            entries.Add((offset, Encoding.UTF8.GetString(index, offset + header, length - header)));
            offset += (length + 8) & ~7;
        }

        return entries;
    }

    private static uint Get(byte[] index, int offset) => BinaryPrimitives.ReadUInt32BigEndian(index.AsSpan(offset));

    private static void Set(byte[] index, int offset, uint value) => BinaryPrimitives.WriteUInt32BigEndian(index.AsSpan(offset), value);
}
