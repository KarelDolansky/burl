using System.Security.Cryptography;
using System.Text;

namespace Burl.Core.Writing;

/// <summary>The id that bytes have as a blob, without the conversions of git.</summary>
internal static class FileObjectId
{
    private const string Blob = "blob";

    /// <param name="content">The bytes.</param>
    /// <param name="length">The number of characters of an id of the repository.</param>
    public static string Of(ReadOnlySpan<byte> content, int length) => Of(Blob, content, length);

    /// <summary>The id of an object of any type.</summary>
    /// <param name="type"><c>blob</c>, <c>tree</c> or <c>commit</c>.</param>
    /// <param name="content">What git stores after the type and the size.</param>
    /// <param name="length">The number of characters of an id of the repository.</param>
    public static string Of(string type, ReadOnlySpan<byte> content, int length)
    {
        using var hash = Create(type, length, content.Length);
        hash.AppendData(content);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <param name="location">The file.</param>
    /// <param name="length">The number of characters of an id of the repository.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    public static async Task<string> OfAsync(string location, int length, CancellationToken cancellationToken)
    {
        await using var stream = File.Open(location, new FileStreamOptions { Share = FileShare.ReadWrite | FileShare.Delete, Options = FileOptions.Asynchronous | FileOptions.SequentialScan });
        using var hash = Create(Blob, length, stream.Length);
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            hash.AppendData(buffer, 0, read);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>The hash of an object up to its content.</summary>
    /// <param name="type"><c>blob</c>, <c>tree</c> or <c>commit</c>.</param>
    /// <param name="length">The number of characters of an id of the repository.</param>
    /// <param name="size">The size of the content.</param>
    public static IncrementalHash Create(string type, int length, long size)
    {
        var hash = CreateHash(length);
        hash.AppendData(Encoding.ASCII.GetBytes($"{type} {size}\0"));
        return hash;
    }

    /// <param name="length">The number of characters of an id of the repository.</param>
    public static IncrementalHash CreateHash(int length) =>
        IncrementalHash.CreateHash(length == SHA256.HashSizeInBytes * 2 ? HashAlgorithmName.SHA256 : HashAlgorithmName.SHA1);
}
