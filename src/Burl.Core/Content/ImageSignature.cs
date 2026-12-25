namespace Burl.Core.Content;

/// <summary>Recognises by their first bytes the images that a browser shows.</summary>
internal static class ImageSignature
{
    private static ReadOnlySpan<byte> Png => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static ReadOnlySpan<byte> Jpeg => [0xFF, 0xD8, 0xFF];

    private static ReadOnlySpan<byte> Icon => [0x00, 0x00, 0x01, 0x00];

    /// <summary>The media type, or null when the content is no such image, for example the target of a symbolic link.</summary>
    public static string? MediaType(ReadOnlySpan<byte> content)
    {
        if (content.StartsWith(Png))
        {
            return "image/png";
        }

        if (content.StartsWith(Jpeg))
        {
            return "image/jpeg";
        }

        if (content.StartsWith("GIF87a"u8) || content.StartsWith("GIF89a"u8))
        {
            return "image/gif";
        }

        if (content.StartsWith("BM"u8))
        {
            return "image/bmp";
        }

        if (content.StartsWith(Icon))
        {
            return "image/x-icon";
        }

        if (content.Length < 12)
        {
            return null;
        }

        if (content.StartsWith("RIFF"u8) && content[8..].StartsWith("WEBP"u8))
        {
            return "image/webp";
        }

        // The brand of an AVIF file is "avif" or "avis", or "mif1" with the others in a list after it.
        return content[4..].StartsWith("ftypavi"u8) || content[4..].StartsWith("ftypmif1"u8) ? "image/avif" : null;
    }
}
