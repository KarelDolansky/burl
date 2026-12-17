using System.Security.Cryptography;

namespace Burl.Core.Content;

/// <summary>Identifies file bytes, so a save can tell whether the file changed since it was read.</summary>
public static class ContentHash
{
    /// <summary>Lower-case hex SHA-256 of the bytes.</summary>
    public static string Of(ReadOnlySpan<byte> content) => Convert.ToHexStringLower(SHA256.HashData(content));
}
