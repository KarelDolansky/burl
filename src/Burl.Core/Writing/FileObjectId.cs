using System.Security.Cryptography;
using System.Text;

namespace Burl.Core.Writing;

/// <summary>The id that the bytes of a file have as a blob, without the conversions of git.</summary>
internal static class FileObjectId
{
    /// <param name="location">The file.</param>
    /// <param name="length">The number of characters of an id of the repository.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    public static async Task<string> OfAsync(string location, int length, CancellationToken cancellationToken)
    {
        await using var stream = File.Open(location, new FileStreamOptions { Share = FileShare.ReadWrite | FileShare.Delete, Options = FileOptions.Asynchronous | FileOptions.SequentialScan });
        using var hash = IncrementalHash.CreateHash(length == SHA256.HashSizeInBytes * 2 ? HashAlgorithmName.SHA256 : HashAlgorithmName.SHA1);
        hash.AppendData(Encoding.ASCII.GetBytes($"blob {stream.Length}\0"));
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            hash.AppendData(buffer, 0, read);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
