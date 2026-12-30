using System.Collections.Frozen;
using Burl.Core.Parsing;
using Burl.Core.Repositories;
using Burl.Core.Trust;

namespace Burl.Core.GitSettings;

/// <summary>Prepares the settings that git reads to be shown: which of them hold, which run programs, and without secrets (<see cref="SettingsSecrets"/>).</summary>
internal static class SettingsListing
{
    /// <summary>git adds up the values of these, as <c>section.variable</c> or, with a subsection, <c>section.*.variable</c>.</summary>
    private static readonly FrozenSet<string> Lists = FrozenSet.Create(
        StringComparer.Ordinal,
        "blame.ignorerevsfile", "branch.*.merge", "core.gitproxy", "credential.helper", "credential.*.helper", "fetch.hiderefs", "format.cc", "format.headers",
        "format.to", "fsck.skiplist", "gui.recentrepo", "hook.*.event", "http.extraheader", "http.*.extraheader", "include.path", "includeif.*.path",
        "init.templatedir", "log.excludedecoration", "maintenance.repo", "notes.displayref", "notes.rewriteref", "pack.preferbitmaptips", "push.pushoption",
        "receive.hiderefs", "receive.procreceiverefs", "remote.*.fetch", "remote.*.push", "remote.*.pushurl", "remote.*.serveroption", "remote.*.url",
        "safe.directory", "sendemail.bcc", "sendemail.cc", "sendemail.to", "sendemail.*.bcc", "sendemail.*.cc", "sendemail.*.to", "submodule.active", "transfer.hiderefs", "uploadpack.blobpackfileuri",
        "uploadpack.hiderefs", "url.*.insteadof", "url.*.pushinsteadof", "versionsort.suffix");

    /// <summary>git runs the values of these, or programs that they lead to.</summary>
    private static readonly FrozenSet<string> Programs = FrozenSet.Create(
        StringComparer.Ordinal,
        "browser.*.cmd", "browser.*.path", "core.alternaterefscommand", "core.askpass", "core.editor", "core.gitproxy", "core.hookspath", "core.pager", "core.sshcommand",
        "credential.helper", "credential.*.helper", "diff.external", "diff.*.command", "diff.*.textconv",
        "difftool.*.cmd", "difftool.*.path", "filter.*.clean", "filter.*.process", "filter.*.smudge",
        "gc.recentobjectshook", "gpg.program", "gpg.*.defaultkeycommand", "gpg.*.program", "guitool.*.cmd", "hook.*.command", "imap.tunnel",
        "init.templatedir", "instaweb.httpd", "interactive.difffilter", "man.*.cmd", "man.*.path", "merge.*.driver", "mergetool.*.cmd", "mergetool.*.path",
        "remote.*.receivepack", "remote.*.uploadpack", "remote.*.vcs", "sendemail.cccmd", "sendemail.headercmd", "sendemail.sendmailcmd",
        "sendemail.tocmd", "sendemail.*.cccmd", "sendemail.*.headercmd", "sendemail.*.sendmailcmd", "sendemail.*.tocmd", "sequence.editor", "tar.*.command", "trailer.*.cmd", "trailer.*.command", "uploadpack.packobjectshook");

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
            .. entries.Select(entry =>
            {
                var runsProgram = RunsProgram(entry);
                return new ListedSetting(
                    SettingsSecrets.KeyOf(entry.Key),
                    SettingsSecrets.ValueOf(entry, isCommand: runsProgram && !IsPath(entry)),
                    OriginOf(entry),
                    fileOf(entry.Origin),
                    !ReferenceEquals(last[entry.Key], entry) && !Lists.Contains(GeneralKey(entry.Key)),
                    runsProgram);
            }),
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
        var (section, subsection, variable) = ConfigKey.Split(entry.Key);
        return section switch
        {
            // The rest is a command of git. An alias can also have its name in the subsection.
            "alias" => entry.Value?.StartsWith('!') == true,
            "pager" => RepositoryConfig.Boolean(entry.Value) is null,
            "core" when entry.Key == "core.fsmonitor" => RepositoryConfig.Boolean(entry.Value) is null,
            "remote" when entry.Key.EndsWith("url", StringComparison.Ordinal) => entry.Value?.StartsWith("ext::", StringComparison.Ordinal) == true,

            // Git LFS has the kind of its programs in the subsection, and takes it in any case.
            "lfs" when subsection?.StartsWith("customtransfer.", StringComparison.OrdinalIgnoreCase) == true => variable is "args" or "path",
            "lfs" when subsection?.StartsWith("extension.", StringComparison.OrdinalIgnoreCase) == true => variable is "clean" or "smudge",

            // A name of a server, or the path of a program with its options.
            "sendemail" when entry.Key.EndsWith(".smtpserver", StringComparison.Ordinal) => entry.Value is ['/' or '~', ..] or [_, ':', '/' or '\\', ..],
            "submodule" when subsection is not null && entry.Key.EndsWith(".update", StringComparison.Ordinal) => entry.Value?.StartsWith('!') == true,
            _ => !string.IsNullOrEmpty(entry.Value) && Programs.Contains(GeneralKey(entry.Key)),
        };
    }

    /// <summary>The value is the path of a program or a folder with programs, which has no options.</summary>
    private static bool IsPath(ConfigEntry entry) => ConfigKey.Split(entry.Key).Variable is "askpass" or "hookspath" or "path" or "program" or "templatedir";

    private static string GeneralKey(string key) =>
        ConfigKey.Split(key) is var (section, subsection, variable) && subsection is null ? key : $"{section}.*.{variable}";
}
