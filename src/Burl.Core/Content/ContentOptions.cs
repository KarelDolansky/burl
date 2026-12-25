using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace Burl.Core.Content;

public sealed class ContentOptions
{
    public const string SectionName = "Burl:Content";

    /// <summary>Files larger than this are announced instead of shown, until the user asks for them.</summary>
    [Range(1, int.MaxValue)]
    public int MaxInlineBytes { get; set; } = 5 * 1024 * 1024;

    /// <summary>
    /// Encoding for text that is neither marked nor valid UTF-8 (web name, for example <c>windows-1250</c>).
    /// Empty: the Windows ANSI code page on Windows, <c>windows-1252</c> elsewhere.
    /// </summary>
    public string? FallbackEncoding { get; set; }
}

[OptionsValidator]
public sealed partial class ContentOptionsValidator : IValidateOptions<ContentOptions>;
