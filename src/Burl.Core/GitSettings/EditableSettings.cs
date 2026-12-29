using System.Collections.Frozen;
using Burl.Core.Branches;
using Burl.Core.Git;
using Burl.Core.Repositories;

namespace Burl.Core.GitSettings;

/// <summary>
/// The allowlist of settings that Burl writes. Everything else is only shown: settings that name programs, and those with which
/// git would read the repository in another way (<c>core.bare</c>, <c>extensions.*</c>, <c>core.ignoreCase</c>).
/// </summary>
public static class EditableSettings
{
    private const int MaxLength = 1000;

    private static readonly string[] YesOrNo = ["true", "false"];

    /// <summary>git leaves these characters out of a name and of an e-mail address.</summary>
    private const string Ignored = ".,:;<>\"\\' ";

    private static readonly FrozenSet<string> Keys = All(new GitVersion(int.MaxValue, 0, 0), isWindows: true).Select(setting => setting.Key).ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Whether Burl writes a key, spelled as in <see cref="EditableSetting.Key"/>.</summary>
    public static bool Contains(string key) => Keys.Contains(key);

    /// <summary>The settings that a version of git knows. An older one ends with an error at some values of a newer one.</summary>
    /// <param name="version">The version of git.</param>
    /// <param name="isWindows">git runs on Windows.</param>
    public static IReadOnlyList<EditableSetting> All(GitVersion version, bool isWindows)
    {
        ArgumentNullException.ThrowIfNull(version);
        return
        [
            new(EditableSettingName.UserName, "user.name", [], null),
            new(EditableSettingName.UserEmail, "user.email", [], null),

            new(EditableSettingName.CommitGpgSign, "commit.gpgSign", YesOrNo, "false"),
            new(EditableSettingName.TagGpgSign, "tag.gpgSign", YesOrNo, "false"),
            new(EditableSettingName.GpgFormat, "gpg.format", Since(2, 34) ? ["openpgp", "ssh", "x509"] : ["openpgp", "x509"], "openpgp"),
            new(EditableSettingName.UserSigningKey, "user.signingKey", [], null),

            new(EditableSettingName.PullRebase, "pull.rebase", ["false", "true", "merges"], null),
            new(EditableSettingName.PullFf, "pull.ff", ["true", "only", "false"], "true"),
            new(EditableSettingName.RebaseAutoStash, "rebase.autoStash", YesOrNo, "false"),
            new(EditableSettingName.FetchPrune, "fetch.prune", YesOrNo, "false"),
            new(EditableSettingName.PushDefault, "push.default", ["simple", "current", "upstream", "nothing"], "simple"),
            .. Since(2, 37) ? [new(EditableSettingName.PushAutoSetupRemote, "push.autoSetupRemote", YesOrNo, "false")] : Array.Empty<EditableSetting>(),
            new(EditableSettingName.PushFollowTags, "push.followTags", YesOrNo, "false"),

            new(EditableSettingName.InitDefaultBranch, "init.defaultBranch", [], Since(3, 0) ? "main" : "master", IsForAllOnly: true),
            new(EditableSettingName.MergeConflictStyle, "merge.conflictStyle", Since(2, 35) ? ["merge", "diff3", "zdiff3"] : ["merge", "diff3"], "merge"),
            new(EditableSettingName.RerereEnabled, "rerere.enabled", YesOrNo, "false"),
            new(EditableSettingName.DiffAlgorithm, "diff.algorithm", ["myers", "minimal", "patience", "histogram"], "myers"),

            new(EditableSettingName.CoreAutoCrlf, "core.autocrlf", ["false", "input", "true"], "false"),
            .. Since(2, 36) ? [new(EditableSettingName.CoreFsync, "core.fsync", ["all"], null)] : Array.Empty<EditableSetting>(),
            .. isWindows ? [new(EditableSettingName.CoreLongPaths, "core.longpaths", YesOrNo, "false")] : Array.Empty<EditableSetting>(),
        ];

        bool Since(int major, int minor) => version >= new GitVersion(major, minor, 0);
    }

    /// <summary>The value in the form of <see cref="EditableSetting.Choices"/>, as git reads it.</summary>
    /// <param name="setting">The setting.</param>
    /// <param name="value">The value as git lists it; <see langword="null"/> for a key without one.</param>
    public static string Normalize(EditableSetting setting, string? value)
    {
        ArgumentNullException.ThrowIfNull(setting);
        if (setting.Choices.Contains("true") && RepositoryConfig.Boolean(value) is { } boolean)
        {
            return boolean ? "true" : "false";
        }

        return (setting.Name, value) switch
        {
            (EditableSettingName.DiffAlgorithm, not null) when value.Equals("default", StringComparison.OrdinalIgnoreCase) => "myers",
            (EditableSettingName.DiffAlgorithm or EditableSettingName.CoreAutoCrlf, not null) when setting.Choices.Contains(value, StringComparer.OrdinalIgnoreCase) => value.ToLowerInvariant(),
            (EditableSettingName.PullRebase, "m") => "merges",
            (_, null) => string.Empty,
            _ => value,
        };
    }

    /// <summary>Checks a value before git sees it.</summary>
    /// <exception cref="ArgumentException">git would not take the value, or would take it for something else.</exception>
    public static void EnsureValid(EditableSetting setting, string value)
    {
        ArgumentNullException.ThrowIfNull(setting);
        ArgumentNullException.ThrowIfNull(value);
        if (setting.Choices.Count > 0)
        {
            if (!setting.Choices.Contains(value))
            {
                throw new ArgumentException($"'{value}' is none of the values of {setting.Key}: {string.Join(", ", setting.Choices)}.");
            }

            return;
        }

        if (value.Length is 0 or > MaxLength || value != value.Trim() || value[0] == '-' || value.Any(char.IsControl))
        {
            throw new ArgumentException($"{setting.Key} needs a text of one line that does not start with '-'.");
        }

        switch (setting.Name)
        {
            case EditableSettingName.InitDefaultBranch:
                RefName.ValidateBranch(value);
                break;
            case EditableSettingName.UserName or EditableSettingName.UserEmail when value.All(character => Ignored.Contains(character, StringComparison.Ordinal)) || value.AsSpan().ContainsAny('<', '>'):
                throw new ArgumentException($"git does not take '{value}' for {setting.Key}: it needs letters or digits, and no '<' or '>'.");
            case EditableSettingName.UserEmail when value.Any(char.IsWhiteSpace):
                throw new ArgumentException($"'{value}' is no e-mail address: it contains a space.");
        }
    }
}
