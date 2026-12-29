using System.Text.RegularExpressions;
using Burl.Core.Parsing;
using Burl.Core.Repositories;
using Burl.Core.Trust;

namespace Burl.Core.Writing;

/// <summary>What the settings say about line endings.</summary>
/// <param name="WritesCarriageReturns">git ends the lines of a text with CR LF in the working tree when no attribute says how.</param>
/// <param name="ConvertsOthers">git also converts the texts among the files that no attribute calls text or binary.</param>
/// <param name="IsSilent">The user has turned off git's warnings of files that do not come back as they were.</param>
/// <param name="Filters">The names of the filters that change a file before git looks at its line endings.</param>
/// <param name="Smudges">The names of the filters that change a file when git writes it.</param>
internal sealed partial record LineEndingSettings(
    bool WritesCarriageReturns, bool ConvertsOthers, bool IsSilent, IReadOnlySet<string> Filters, IReadOnlySet<string> Smudges)
{
    private static readonly KeyValuePair<string, string> Warn = new("core.safecrlf", "warn");

    public static LineEndingSettings Default { get; } = new(WritesCarriageReturns: false, ConvertsOthers: false, IsSilent: false, new HashSet<string>(), new HashSet<string>());

    /// <param name="config">All settings, as git lists them.</param>
    /// <param name="isWindows">The system ends lines with CR LF.</param>
    public static LineEndingSettings Of(IReadOnlyList<ConfigEntry> config, bool isWindows)
    {
        var filters = config
            .Where(entry => !string.IsNullOrEmpty(entry.Value))
            .Select(entry => ConfigKey.Split(entry.Key))
            .Where(key => key is ("filter", { }, _))
            .ToLookup(key => key.Variable, key => key.Subsection!);
        var safety = Last(config, "core.safecrlf");
        var conversion = Last(config, "core.autocrlf");
        return new LineEndingSettings(
            WritesCrLf(conversion, Last(config, "core.eol")?.Value, isWindows),
            ConvertsOthers: conversion is not null && (IsInput(conversion) || RepositoryConfig.IsTrue(conversion.Value)),
            IsSilent: safety is not null && RepositoryConfig.Boolean(safety.Value) == false,
            filters["clean"].Concat(filters["process"]).ToHashSet(StringComparer.Ordinal),
            filters["smudge"].Concat(filters["process"]).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>Makes git warn, for the commands whose warnings are read (<see cref="BinaryAsText.Reported"/>).</summary>
    public IReadOnlyList<KeyValuePair<string, string>> SettingsOf(IReadOnlyList<string> arguments) =>
        IsSilent && arguments is ["add", ..] or ["stash", "create"] ? [Warn] : [];

    /// <summary>Whether a filter changes the file when git stores or writes it.</summary>
    /// <param name="attributes">What <c>git check-attr</c> says of the file.</param>
    public bool HasFilter(IReadOnlyDictionary<string, string> attributes) => Filters.Contains(attributes["filter"]) || Smudges.Contains(attributes["filter"]);

    /// <summary>Whether git keeps the file in another encoding than the working tree.</summary>
    /// <param name="attributes">What <c>git check-attr</c> says of the file.</param>
    public static bool IsEncoded(IReadOnlyDictionary<string, string> attributes) => attributes["working-tree-encoding"] is not ("unspecified" or "unset" or "set");

    /// <summary>What else than the line endings git changes when it stores or writes the file.</summary>
    /// <param name="attributes">What <c>git check-attr</c> says of it.</param>
    /// <returns>The filter and the encoding; null for none.</returns>
    public (string? Filter, string? Encoding) ConversionOf(IReadOnlyDictionary<string, string> attributes) =>
        (HasFilter(attributes) ? attributes["filter"] : null, IsEncoded(attributes) ? attributes["working-tree-encoding"] : null);

    /// <summary>Whether git has something else than the bytes of the file before it looks at the line endings.</summary>
    /// <param name="attributes">What <c>git check-attr</c> says of the file.</param>
    public bool IsChangedBefore(IReadOnlyDictionary<string, string> attributes) =>
        Filters.Contains(attributes["filter"]) || WideEncoding().IsMatch(attributes["working-tree-encoding"]);

    /// <summary>Whether git changes the bytes of a binary file, when it stores the file or when it writes it again.</summary>
    /// <param name="found">The line feeds of the file.</param>
    /// <param name="attributes">What <c>git check-attr</c> says of it.</param>
    public bool Change(LineFeeds found, IReadOnlyDictionary<string, string> attributes) =>
        !IsChangedBefore(attributes)
        && WritesCarriageReturnsTo(attributes) is { } writes
        && (found.HasFlag(LineFeeds.WithCarriageReturn) || (found.HasFlag(LineFeeds.Alone) && writes));

    /// <summary>Whether git changes the bytes of a binary content when it writes it into the working tree.</summary>
    /// <param name="found">The line feeds of the content.</param>
    /// <param name="attributes">What <c>git check-attr</c> says of the file.</param>
    public bool ChangeWritten(LineFeeds found, IReadOnlyDictionary<string, string> attributes) =>
        found.HasFlag(LineFeeds.Alone) && WritesCarriageReturnsTo(attributes) == true;

    /// <summary>Whether git stores the lines of a file without carriage returns, also when the repository has them already.</summary>
    /// <param name="attributes">What <c>git check-attr</c> says of it.</param>
    public bool StoresNoCarriageReturns(IReadOnlyDictionary<string, string> attributes) => WritesCarriageReturnsTo(attributes) is not null;

    /// <summary>Whether git looks at the content of a file to find out if it is a text. It leaves CR LF there that the repository has.</summary>
    /// <param name="attributes">What <c>git check-attr</c> says of it.</param>
    public bool IsAuto(IReadOnlyDictionary<string, string> attributes) =>
        TextOf(attributes) == "auto" || (ConvertsOthers && TextOf(attributes) != "unset" && !StoresNoCarriageReturns(attributes));

    /// <summary>Whether the lines of a text end with CR LF in the working tree; null when the attributes do not call the file text.</summary>
    private bool? WritesCarriageReturnsTo(IReadOnlyDictionary<string, string> attributes)
    {
        // `eol` implies `text`.
        var text = TextOf(attributes);
        return attributes["eol"] switch
        {
            _ when text is "unset" or "auto" => null,
            "crlf" => true,
            "lf" => false,
            _ => text switch { "set" => WritesCarriageReturns, "input" => false, _ => null },
        };
    }

    /// <summary>A text in one of them has NUL bytes, and git converts its lines in UTF-8.</summary>
    [GeneratedRegex("^(?:UTF-?(?:16|32)|UCS-?[24])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WideEncoding();

    /// <summary><c>crlf</c> is an older name of <c>text</c>.</summary>
    private static string TextOf(IReadOnlyDictionary<string, string> attributes) =>
        IsKnown(attributes["text"]) ? attributes["text"] : attributes["crlf"];

    private static bool IsKnown(string text) => text is "set" or "unset" or "auto" or "input";

    private static bool WritesCrLf(ConfigEntry? conversion, string? ending, bool isWindows)
    {
        if (conversion is not null && IsInput(conversion))
        {
            return false;
        }

        return (conversion is not null && RepositoryConfig.IsTrue(conversion.Value)) || ending?.ToUpperInvariant() switch
        {
            "CRLF" => true,
            "LF" => false,
            _ => isWindows,
        };
    }

    private static bool IsInput(ConfigEntry conversion) => string.Equals(conversion.Value, "input", StringComparison.OrdinalIgnoreCase);

    private static ConfigEntry? Last(IReadOnlyList<ConfigEntry> config, string key) => config.LastOrDefault(entry => entry.Key == key);
}

/// <summary>The kinds of line feeds in a file.</summary>
[Flags]
internal enum LineFeeds
{
    None = 0,
    Alone = 1,

    /// <summary>After a carriage return.</summary>
    WithCarriageReturn = 2,
}
