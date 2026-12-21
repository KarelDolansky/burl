using Burl.Core.Parsing;

namespace Burl.Core.Trust;

/// <summary>A repository-local config variable that makes git run a program.</summary>
/// <param name="Key">Canonical config key.</param>
/// <param name="Value">The program or command line.</param>
/// <param name="Origin">The file that defines it.</param>
public sealed record CommandSetting(string Key, string Value, string Origin);

/// <summary>
/// Knows which config variables run programs during the read operations Burl uses, and the <c>-c</c> overrides that
/// disable them for an untrusted repository; and which programs of the repository write operations would run
/// (hooks, merge drivers), which keep writes off until the user trusts it.
/// </summary>
public static class RepositoryCommandSettings
{
    /// <summary>Hook names git runs for local operations (githooks(5)); a file with another name never runs.</summary>
    private static readonly string[] HookNames =
    [
        "applypatch-msg", "pre-applypatch", "post-applypatch", "pre-commit", "pre-merge-commit", "prepare-commit-msg",
        "commit-msg", "post-commit", "pre-rebase", "post-checkout", "post-merge", "pre-push", "pre-receive", "update",
        "proc-receive", "post-receive", "post-update", "reference-transaction", "push-to-checkout", "pre-auto-gc",
        "post-rewrite", "sendemail-validate", "fsmonitor-watchman", "post-index-change",
    ];

    /// <summary>Repository-local variables that would run a program.</summary>
    public static IReadOnlyList<CommandSetting> Detect(IEnumerable<ConfigEntry> entries) =>
        [.. entries
            .Where(e => e.IsRepositoryLocal && e.Value is { Length: > 0 } && IsCommand(e.Key, e.Value))
            .Select(e => new CommandSetting(e.Key, e.Value!, e.Origin))];

    /// <summary>
    /// Programs of the repository that write operations would run, beyond <see cref="Detect"/>: hook programs of
    /// <c>hook.&lt;name&gt;.command</c>, merge drivers, the programs of fetch and push (<c>remote.&lt;name&gt;.uploadpack</c>
    /// and <c>receivepack</c>, <c>core.askPass</c>, <c>core.gitProxy</c>, an allowed <c>ext::</c> transport), a
    /// repository-local <c>core.hooksPath</c>, and, without one, the
    /// hooks in the repository's own hooks directory. Hooks in a <c>core.hooksPath</c> from the user's global or system
    /// config are the user's own and not listed. On Linux and macOS git runs only executable hooks.
    /// </summary>
    /// <param name="entries">The repository's config from <see cref="Repositories.RepositoryConfig.ReadAsync"/>.</param>
    /// <param name="commonDirectory">The directory shared by all worktrees, which holds <c>hooks</c>.</param>
    public static IReadOnlyList<CommandSetting> DetectForWrites(IReadOnlyList<ConfigEntry> entries, string commonDirectory)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentException.ThrowIfNullOrEmpty(commonDirectory);

        var settings = entries
            .Where(e => e.IsRepositoryLocal && e.Value is { Length: > 0 } && IsWriteCommand(e.Key, e.Value))
            .Select(e => new CommandSetting(e.Key, e.Value!, e.Origin))
            .ToList();

        var hooksPath = entries.LastOrDefault(e => string.Equals(e.Key, "core.hookspath", StringComparison.Ordinal));
        if (hooksPath is null)
        {
            var directory = Path.Combine(commonDirectory, "hooks");
            settings.AddRange(HookNames
                .Select(name => Path.Combine(directory, name))
                .Where(IsRunnableHook)
                .Select(path => new CommandSetting("hooks/" + Path.GetFileName(path), path, directory)));
        }
        else if (hooksPath.IsRepositoryLocal && hooksPath.Value is { Length: > 0 })
        {
            settings.Add(new CommandSetting(hooksPath.Key, hooksPath.Value, hooksPath.Origin));
        }

        return settings;
    }

    private static bool IsWriteCommand(string key, string value)
    {
        var (section, subsection, variable) = Split(key);
        return (section, variable) switch
        {
            ("hook", "command") => subsection is not null,
            ("merge", "driver") => subsection is not null,

            // Fetch, pull and push: the program run on the other side of a local or SSH remote, the program that asks
            // for a password, the proxy command of git:// remotes, and allowing the ext:: transport, whose URL is a
            // command line.
            ("remote", "uploadpack" or "receivepack") => subsection is not null,
            ("core", "askpass" or "gitproxy") => true,
            ("protocol", "allow") => (subsection is null || subsection == "ext") && !string.Equals(value, "never", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    private static bool IsRunnableHook(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        return OperatingSystem.IsWindows()
            || (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
    }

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
