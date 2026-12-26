using System.Text.RegularExpressions;
using Burl.Core.Parsing;
using Burl.Core.Repositories;
using Burl.Core.Trust;

namespace Burl.Core.Writing;

/// <summary>What the settings say about line endings.</summary>
/// <param name="WritesCarriageReturns">git ends the lines of a text with CR LF in the working tree when no attribute says how.</param>
/// <param name="IsSilent">The user has turned off git's warnings of files that do not come back as they were.</param>
/// <param name="Filters">The names of the filters that change a file before git looks at its line endings.</param>
internal sealed partial record LineEndingSettings(bool WritesCarriageReturns, bool IsSilent, IReadOnlySet<string> Filters)
{
    private static readonly KeyValuePair<string, string> Warn = new("core.safecrlf", "warn");

    public static LineEndingSettings Default { get; } = new(WritesCarriageReturns: false, IsSilent: false, new HashSet<string>());

    /// <param name="config">All settings, as git lists them.</param>
    /// <param name="isWindows">The system ends lines with CR LF.</param>
    public static LineEndingSettings Of(IReadOnlyList<ConfigEntry> config, bool isWindows)
    {
        var filters = config
            .Where(entry => !string.IsNullOrEmpty(entry.Value))
            .Select(entry => ConfigKey.Split(entry.Key))
            .Where(key => key is ("filter", { }, "clean" or "process"))
            .Select(key => key.Subsection!)
            .ToHashSet(StringComparer.Ordinal);
        var safety = Last(config, "core.safecrlf");
        return new LineEndingSettings(
            WritesCrLf(Last(config, "core.autocrlf"), Last(config, "core.eol")?.Value, isWindows),
            IsSilent: safety is not null && RepositoryConfig.Boolean(safety.Value) == false,
            filters);
    }

    /// <summary>Makes git warn, for the commands whose warnings are read (<see cref="BinaryAsText.Reported"/>).</summary>
    public IReadOnlyList<KeyValuePair<string, string>> SettingsOf(IReadOnlyList<string> arguments) =>
        IsSilent && arguments is ["add", ..] or ["stash", "create"] ? [Warn] : [];

    /// <summary>Whether git has something else than the bytes of the file before it looks at the line endings.</summary>
    /// <param name="attributes">What <c>git check-attr</c> says of the file.</param>
    public bool IsChangedBefore(IReadOnlyDictionary<string, string> attributes) =>
        Filters.Contains(attributes["filter"]) || WideEncoding().IsMatch(attributes["working-tree-encoding"]);

    /// <summary>Whether git changes the bytes of a binary file, when it stores the file or when it writes it again.</summary>
    /// <param name="found">The line feeds of the file.</param>
    /// <param name="attributes">What <c>git check-attr</c> says of it.</param>
    public bool Change(LineFeeds found, IReadOnlyDictionary<string, string> attributes)
    {
        if (IsChangedBefore(attributes))
        {
            return false;
        }

        // `crlf` is an older name of `text`. `eol` implies `text`.
        var text = IsKnown(attributes["text"]) ? attributes["text"] : attributes["crlf"];
        var writesCrLf = attributes["eol"] switch
        {
            _ when text is "unset" or "auto" => null,
            "crlf" => true,
            "lf" => false,
            _ => text switch { "set" => WritesCarriageReturns, "input" => false, _ => (bool?)null },
        };
        return writesCrLf is { } writes && (found == LineFeeds.WithCarriageReturn || (found == LineFeeds.Alone && writes));
    }

    /// <summary>A text in one of them has NUL bytes, and git converts its lines in UTF-8.</summary>
    [GeneratedRegex("^(?:UTF-?(?:16|32)|UCS-?[24])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WideEncoding();

    private static bool IsKnown(string text) => text is "set" or "unset" or "auto" or "input";

    private static bool WritesCrLf(ConfigEntry? conversion, string? ending, bool isWindows)
    {
        if (conversion is not null && string.Equals(conversion.Value, "input", StringComparison.OrdinalIgnoreCase))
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

    private static ConfigEntry? Last(IReadOnlyList<ConfigEntry> config, string key) => config.LastOrDefault(entry => entry.Key == key);
}

/// <summary>The line feeds of a file.</summary>
internal enum LineFeeds
{
    None,
    Alone,

    /// <summary>At least one follows a carriage return.</summary>
    WithCarriageReturn,
}
