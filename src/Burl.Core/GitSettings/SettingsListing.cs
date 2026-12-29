using System.Collections.Frozen;
using System.Text.RegularExpressions;
using Burl.Core.Parsing;
using Burl.Core.Remotes;
using Burl.Core.Repositories;
using Burl.Core.Trust;

namespace Burl.Core.GitSettings;

/// <summary>Prepares the settings that git reads to be shown: which of them hold, which run programs, and nothing secret.</summary>
internal static partial class SettingsListing
{
    /// <summary>git adds up the values of these, as <c>section.variable</c> or, with a subsection, <c>section.*.variable</c>.</summary>
    private static readonly FrozenSet<string> Lists = FrozenSet.Create(
        StringComparer.Ordinal,
        "blame.ignorerevsfile", "branch.*.merge", "credential.helper", "credential.*.helper", "fetch.hiderefs", "fsck.skiplist", "http.extraheader",
        "http.*.extraheader", "include.path", "includeif.*.path", "init.templatedir", "log.excludedecoration", "maintenance.repo", "notes.displayref", "notes.rewriteref",
        "push.pushoption", "receive.hiderefs", "remote.*.fetch", "remote.*.push", "remote.*.pushurl", "remote.*.serveroption", "remote.*.url",
        "safe.directory", "submodule.active", "transfer.hiderefs", "uploadpack.hiderefs", "url.*.insteadof", "url.*.pushinsteadof", "versionsort.suffix");

    /// <summary>git runs the values of these, or programs that they lead to.</summary>
    private static readonly FrozenSet<string> Programs = FrozenSet.Create(
        StringComparer.Ordinal,
        "browser.*.cmd", "browser.*.path", "core.askpass", "core.editor", "core.gitproxy", "core.hookspath", "core.pager", "core.sshcommand",
        "credential.helper", "credential.*.helper", "diff.external", "diff.*.command", "diff.*.textconv",
        "difftool.*.cmd", "difftool.*.path", "filter.*.clean", "filter.*.process", "filter.*.smudge",
        "gpg.program", "gpg.*.program", "gpg.ssh.defaultkeycommand", "guitool.*.cmd", "hook.*.command", "init.templatedir", "interactive.difffilter",
        "man.*.cmd", "man.*.path", "merge.*.driver", "mergetool.*.cmd", "mergetool.*.path",
        "remote.*.receivepack", "remote.*.uploadpack", "remote.*.vcs", "sendemail.cccmd", "sendemail.headercmd", "sendemail.tocmd",
        "sequence.editor", "trailer.*.cmd", "trailer.*.command", "uploadpack.packobjectshook");

    /// <param name="entries">The settings as git lists them.</param>
    /// <param name="fileOf">How to show the file of an origin.</param>
    public static IReadOnlyList<ListedSetting> Of(IReadOnlyList<ConfigEntry> entries, Func<string, string?> fileOf)
    {
        var last = new Dictionary<string, ConfigEntry>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            last[entry.Key] = entry;
        }

        return
        [
            .. entries.Select(entry => new ListedSetting(
                KeyWithoutCredentials(entry.Key),
                IsSecret(entry) ? null : RemoteUrl.WithoutCredentials(entry.Value ?? "true"),
                OriginOf(entry),
                fileOf(entry.Origin),
                !ReferenceEquals(last[entry.Key], entry) && !Lists.Contains(GeneralKey(entry.Key)),
                RunsProgram(entry))),
        ];
    }

    public static SettingOrigin OriginOf(ConfigEntry entry) => entry.Scope switch
    {
        GitScope.System => SettingOrigin.System,
        GitScope.User => SettingOrigin.AllRepositories,
        _ => SettingOrigin.Repository,
    };

    private static bool RunsProgram(ConfigEntry entry)
    {
        var (section, subsection, _) = ConfigKey.Split(entry.Key);
        return section switch
        {
            // The rest is a command of git. An alias can also have its name in the subsection.
            "alias" => entry.Value?.StartsWith('!') == true,
            "pager" => RepositoryConfig.Boolean(entry.Value) is null,
            "core" when entry.Key == "core.fsmonitor" => RepositoryConfig.Boolean(entry.Value) is null,
            "submodule" when subsection is not null && entry.Key.EndsWith(".update", StringComparison.Ordinal) => entry.Value?.StartsWith('!') == true,
            _ => !string.IsNullOrEmpty(entry.Value) && Programs.Contains(GeneralKey(entry.Key)),
        };
    }

    private static bool IsSecret(ConfigEntry entry) =>
        entry.Value is { Length: > 0 } value && (SecretName().IsMatch(ConfigKey.Split(entry.Key).Variable) || SecretText().IsMatch(value));

    private static string KeyWithoutCredentials(string key) =>
        ConfigKey.Split(key) is (var section, { } subsection, var variable) ? $"{section}.{RemoteUrl.WithoutCredentials(subsection)}.{variable}" : key;

    private static string GeneralKey(string key) =>
        ConfigKey.Split(key) is var (section, subsection, variable) && subsection is null ? key : $"{section}.*.{variable}";

    [GeneratedRegex("extraheader|password|passwd|smtppass|token|secret|api-?key", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SecretName();

    /// <summary>A login in a header or a command, or a token with the prefix of a known service.</summary>
    [GeneratedRegex(@"authorization:|\bbearer\s|(password|passwd|token|secret|api[-_]?key)\s*[=:]|\b(gh[opusr]_|github_pat_|glpat-|xox[abeoprs]-|AKIA|sk-)[A-Za-z0-9]", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SecretText();
}
