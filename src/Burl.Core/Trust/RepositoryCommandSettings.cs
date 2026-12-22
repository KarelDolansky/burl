using Burl.Core.Parsing;

namespace Burl.Core.Trust;

/// <summary>A repository-local config variable that makes git run a program.</summary>
/// <param name="Key">Canonical config key.</param>
/// <param name="Value">The program or command line.</param>
/// <param name="Origin">The file that defines it.</param>
public sealed record CommandSetting(string Key, string Value, string Origin);

/// <summary>
/// Knows which config variables run programs during the read operations Burl uses, and the <c>-c</c> overrides that
/// disable them for an untrusted repository; and what of the repository could make a write run a program (hooks,
/// drivers, every setting not known to be harmless), which keeps writes off until the user trusts it.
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
    /// What keeps writes off until the user trusts the repository, beyond <see cref="Detect"/>: every setting of the
    /// repository that is not known to be harmless (<see cref="HarmlessSettings"/>), its hooks, commands in the list of
    /// a rebase in progress, and <c>submodule.recurse</c> of any scope when there are submodules, whose own config a
    /// checkout would then use. Hooks in a <c>core.hooksPath</c> from the user's global or system config are the
    /// user's own and not listed. On Linux and macOS git runs only executable hooks.
    /// </summary>
    /// <param name="entries">The repository's config from <see cref="Repositories.RepositoryConfig.ReadAsync"/>.</param>
    /// <param name="gitDirectory">The git directory of the working tree, which holds the state of a rebase.</param>
    /// <param name="commonDirectory">The directory shared by all worktrees, which holds <c>hooks</c> and <c>modules</c>.</param>
    public static IReadOnlyList<CommandSetting> DetectForWrites(IReadOnlyList<ConfigEntry> entries, string gitDirectory, string commonDirectory)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentException.ThrowIfNullOrEmpty(gitDirectory);
        ArgumentException.ThrowIfNullOrEmpty(commonDirectory);

        var remotes = entries
            .Where(e => e.Value is { Length: > 0 } && ConfigKey.Split(e.Key) is ("remote", not null, "url"))
            .Select(e => ConfigKey.Split(e.Key).Subsection!)
            .ToHashSet(StringComparer.Ordinal);
        var settings = entries
            .Where(e => e.IsRepositoryLocal && !IsHooksPath(e) && !(e.Value is { Length: > 0 } && IsCommand(e.Key, e.Value)) && !HarmlessSettings.Contains(e, remotes))
            .Select(e => new CommandSetting(e.Key, e.Value ?? "true", e.Origin))
            .ToList();

        var recurse = entries.LastOrDefault(e => string.Equals(e.Key, "submodule.recurse", StringComparison.Ordinal));
        if (recurse is not null && Repositories.RepositoryConfig.IsTrue(recurse.Value) && Directory.Exists(Path.Combine(commonDirectory, "modules")))
        {
            settings.Add(new CommandSetting(recurse.Key, recurse.Value ?? "true", recurse.Origin));
        }

        settings.AddRange(DetectHooks(entries, commonDirectory));
        settings.AddRange(DetectRebaseCommands(gitDirectory));
        return settings;
    }

    private static IEnumerable<CommandSetting> DetectHooks(IReadOnlyList<ConfigEntry> entries, string commonDirectory)
    {
        var hooksPath = entries.LastOrDefault(IsHooksPath);
        if (hooksPath is null)
        {
            var directory = Path.Combine(commonDirectory, "hooks");
            return HookNames
                .Select(name => Path.Combine(directory, name))
                .Where(IsRunnableHook)
                .Select(path => new CommandSetting("hooks/" + Path.GetFileName(path), path, directory));
        }

        return hooksPath.IsRepositoryLocal && hooksPath.Value is { Length: > 0 }
            ? [new CommandSetting(hooksPath.Key, hooksPath.Value, hooksPath.Origin)]
            : [];
    }

    /// <summary>The remaining steps of an interactive rebase; continuing or skipping runs its <c>exec</c> lines.</summary>
    private static IEnumerable<CommandSetting> DetectRebaseCommands(string gitDirectory)
    {
        const string Name = "rebase-merge/git-rebase-todo";
        var file = Path.Combine(gitDirectory, "rebase-merge", "git-rebase-todo");
        string[] lines;
        try
        {
            lines = File.ReadAllLines(file);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return [];
        }

        return lines.Where(line => !HarmlessSettings.IsHarmlessTodoLine(line)).Select(line => new CommandSetting(Name, line.Trim(), file));
    }

    private static bool IsHooksPath(ConfigEntry entry) => string.Equals(entry.Key, "core.hookspath", StringComparison.Ordinal);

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
            var (section, subsection, variable) = ConfigKey.Split(setting.Key);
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
        var (section, subsection, variable) = ConfigKey.Split(key);
        return (section, variable) switch
        {
            // A boolean selects the built-in daemon (true) or nothing (false); anything else is a hook program.
            ("core", "fsmonitor") => !ConfigKey.IsBoolean(value),
            ("core", "sshcommand") => true,
            ("diff", "external") => subsection is null,
            ("diff", "textconv" or "command") => subsection is not null,
            ("filter", "clean" or "smudge" or "process") => subsection is not null,
            ("gpg", "program") => true,
            ("credential", "helper") => true,
            _ => false,
        };
    }
}
