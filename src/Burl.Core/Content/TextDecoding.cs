using System.Runtime.InteropServices;
using System.Text;

namespace Burl.Core.Content;

public sealed record DecodedText(string Text, Encoding Encoding, bool HasByteOrderMark, EncodingSource Source);

/// <summary>
/// Chooses the encoding of a file: byte order mark, then the <c>working-tree-encoding</c> attribute, then strict
/// UTF-8, then the fallback (section 4.8 of the design).
/// </summary>
public static partial class TextDecoding
{
    /// <summary>git's own heuristic: a NUL byte in the first 8000 bytes means binary.</summary>
    private const int BinaryProbeLength = 8000;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    static TextDecoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>Binary unless a UTF-16 byte order mark explains the NUL bytes.</summary>
    public static bool IsBinary(ReadOnlySpan<byte> content) =>
        !IsUtf16LittleEndian(content) && !content.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])
        && content[..Math.Min(content.Length, BinaryProbeLength)].Contains((byte)0);

    /// <param name="content">The bytes.</param>
    /// <param name="requested">An encoding the user picked; it wins over detection.</param>
    /// <param name="attribute">The <c>working-tree-encoding</c> of a working-tree file.</param>
    /// <param name="fallback">For text that is not valid UTF-8.</param>
    public static DecodedText Decode(ReadOnlySpan<byte> content, Encoding? requested, Encoding? attribute, Encoding fallback)
    {
        ArgumentNullException.ThrowIfNull(fallback);

        if (requested is not null)
        {
            var preamble = requested.Preamble;
            var hasBom = !preamble.IsEmpty && content.StartsWith(preamble);
            return new DecodedText(requested.GetString(hasBom ? content[preamble.Length..] : content), requested, hasBom, EncodingSource.RequestedByUser);
        }

        if (DetectByteOrderMark(content) is { } marked)
        {
            return new DecodedText(marked.Encoding.GetString(content[marked.Length..]), marked.Encoding, true, EncodingSource.ByteOrderMark);
        }

        if (attribute is not null)
        {
            return new DecodedText(attribute.GetString(content), attribute, false, EncodingSource.WorkingTreeEncodingAttribute);
        }

        try
        {
            return new DecodedText(StrictUtf8.GetString(content), new UTF8Encoding(false), false, EncodingSource.Utf8);
        }
        catch (DecoderFallbackException)
        {
            return new DecodedText(fallback.GetString(content), fallback, false, EncodingSource.Fallback);
        }
    }

    /// <exception cref="ArgumentException">The name is not a known encoding, or one .NET refuses as insecure (UTF-7).</exception>
    public static Encoding GetEncoding(string name) => GetEncoding(name, EncoderFallback.ReplacementFallback, DecoderFallback.ReplacementFallback);

    /// <inheritdoc cref="GetEncoding(string)"/>
    public static Encoding GetEncoding(string name, EncoderFallback encoderFallback, DecoderFallback decoderFallback)
    {
        try
        {
            return Encoding.GetEncoding(name, encoderFallback, decoderFallback);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            throw new ArgumentException($"'{name}' is not a supported encoding.", nameof(name), ex);
        }
    }

    /// <summary>
    /// Whether decoding the bytes and encoding the text again gives the same bytes. It does not when some of them are
    /// not valid in the encoding, or when the encoding has several byte sequences for one character.
    /// </summary>
    public static bool RoundTrips(ReadOnlySpan<byte> content, Encoding encoding)
    {
        ArgumentNullException.ThrowIfNull(encoding);
        var body = content.StartsWith(encoding.Preamble) ? content[encoding.Preamble.Length..] : content;
        var strict = Encoding.GetEncoding(encoding.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        try
        {
            return strict.GetBytes(strict.GetString(body)).AsSpan().SequenceEqual(body);
        }
        catch (Exception ex) when (ex is DecoderFallbackException or EncoderFallbackException)
        {
            return false;
        }
    }

    /// <summary>The configured fallback, or the platform default: the ANSI code page on Windows, windows-1252 elsewhere.</summary>
    public static Encoding ResolveFallback(string? configured) =>
        !string.IsNullOrWhiteSpace(configured)
            ? Encoding.GetEncoding(configured)
            : Encoding.GetEncoding(OperatingSystem.IsWindows() ? (int)GetACP() : 1252);

    /// <summary>The byte order mark of UTF-32 starts with the one of UTF-16.</summary>
    private static bool IsUtf16LittleEndian(ReadOnlySpan<byte> content) =>
        content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]) && !content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE, 0, 0]);

    private static (Encoding Encoding, int Length)? DetectByteOrderMark(ReadOnlySpan<byte> content)
    {
        if (content.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            return (new UTF8Encoding(true), 3);
        }

        if (IsUtf16LittleEndian(content))
        {
            return (new UnicodeEncoding(bigEndian: false, byteOrderMark: true), 2);
        }

        if (content.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            return (new UnicodeEncoding(bigEndian: true, byteOrderMark: true), 2);
        }

        return null;
    }

    /// <summary>The system ANSI code page (InvariantGlobalization hides it from CultureInfo).</summary>
    [LibraryImport("kernel32.dll")]
    private static partial uint GetACP();
}
