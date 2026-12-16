using Burl.Core.Parsing;

namespace Burl.Core.Trust;

/// <summary>A repository-local config variable that makes git run a program.</summary>
/// <param name="Key">Canonical config key.</param>
/// <param name="Value">The program or command line.</param>
/// <param name="Origin">The file that defines it.</param>
public sealed record CommandSetting(string Key, string Value, string Origin);

/// <summary>
/// Knows which config variables run programs during the read operations Burl uses, and the <c>-c</c> overrides that
/// disable them for an untrusted repository. Keys only used by write or network operations (hooks, merge drivers)
/// are added with the phases that run those operations.
/// </summary>
public static class RepositoryCommandSettings
{
    /// <summary>Repository-local variables that would run a program.</summary>
    public static IReadOnlyList<CommandSetting> Detect(IEnumerable<ConfigEntry> entries) =>
        [.. entries
            .Where(e => e.IsRepositoryLocal && e.Value is { Length: > 0 } && IsCommand(e.Key, e.Value))
            .Select(e => new CommandSetting(e.Key, e.Value!, e.Origin))];

    /// <summary>
    /// Overrides for every git invocation in an untrusted repository. <c>diff.*</c> drivers need none: Burl always
    /// passes <c>--no-ext-diff --no-textconv</c>.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Neutralise(IEnumerable<CommandSetting> settings)
    {
        var overrides = new List<KeyValuePair<string, string>>();
        foreach (var setting in settings)
        {
            var (section, subsection, variable) = Split(setting.Key);
            switch (section, variable)
            {
                case ("core", "fsmonitor"):
                    overrides.Add(new("core.fsmonitor", "false"));
                    break;
                case ("filter", _) when subsection is not null:
                    // Without a command the filter is skipped; "required" would turn the skip into an error.
                    overrides.Add(new($"filter.{subsection}.clean", string.Empty));
                    overrides.Add(new($"filter.{subsection}.smudge", string.Empty));
                    overrides.Add(new($"filter.{subsection}.process", string.Empty));
                    overrides.Add(new($"filter.{subsection}.required", "false"));
                    break;
                case ("gpg", "program"):
                case ("core", "sshcommand"):
                case ("credential", "helper"):
                    overrides.Add(new(setting.Key, string.Empty));
                    break;
                default:
                    break;
            }
        }

        return [.. overrides.DistinctBy(o => o.Key, StringComparer.Ordinal)];
    }

    private static bool IsCommand(string key, string value)
    {
        var (section, subsection, variable) = Split(key);
        return (section, variable) switch
        {
            // A boolean selects the built-in daemon (true) or nothing (false); anything else is a hook program.
            ("core", "fsmonitor") => !IsBoolean(value),
            ("core", "sshcommand") => true,
            ("diff", "external") => subsection is null,
            ("diff", "textconv" or "command") => subsection is not null,
            ("filter", "clean" or "smudge" or "process") => subsection is not null,
            ("gpg", "program") => true,
            ("credential", "helper") => true,
            _ => false,
        };
    }

    private static bool IsBoolean(string value) =>
        value.ToUpperInvariant() is "TRUE" or "FALSE" or "YES" or "NO" or "ON" or "OFF" or "1" or "0";

    private static (string Section, string? Subsection, string Variable) Split(string key)
    {
        var first = key.IndexOf('.', StringComparison.Ordinal);
        var last = key.LastIndexOf('.');
        return first == last
            ? (key[..first], null, key[(last + 1)..])
            : (key[..first], key[(first + 1)..last], key[(last + 1)..]);
    }
}
