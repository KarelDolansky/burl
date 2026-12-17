using System.Text;

namespace Burl.Core.Content;

/// <summary>An encoding the user can pick for a file.</summary>
/// <param name="Name">Web name, as <see cref="FileContent.Encoding"/> reports it and the file endpoint accepts it.</param>
/// <param name="DisplayName">Human-readable name.</param>
/// <param name="IsFallback">Used for text that is neither marked nor valid UTF-8.</param>
public sealed record EncodingChoice(string Name, string DisplayName, bool IsFallback);

/// <summary>The encodings offered in the encoding picker (section 4.8 of the design).</summary>
public static class EncodingCatalog
{
    private static readonly string[] Names =
    [
        "utf-8", "utf-16", "utf-16BE",
        "windows-1250", "windows-1251", "windows-1252", "windows-1253", "windows-1254", "windows-1255", "windows-1256",
        "windows-1257", "windows-1258", "windows-874",
        "iso-8859-1", "iso-8859-2", "iso-8859-5", "iso-8859-7", "iso-8859-15",
        "ibm852", "cp866", "koi8-r", "koi8-u",
        "shift_jis", "euc-jp", "gb2312", "gb18030", "big5", "euc-kr",
    ];

    static EncodingCatalog()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>The offered encodings; the fallback is added when it is not one of them.</summary>
    public static IReadOnlyList<EncodingChoice> Choices(Encoding fallback)
    {
        ArgumentNullException.ThrowIfNull(fallback);
        var encodings = Names.Select(Encoding.GetEncoding).ToList();
        if (!encodings.Any(encoding => encoding.CodePage == fallback.CodePage))
        {
            encodings.Add(fallback);
        }

        return [.. encodings.Select(encoding => new EncodingChoice(encoding.WebName, encoding.EncodingName, encoding.CodePage == fallback.CodePage))];
    }
}
