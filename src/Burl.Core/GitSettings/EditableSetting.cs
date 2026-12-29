namespace Burl.Core.GitSettings;

/// <summary>The settings of git that Burl changes. None of them makes git run a program that the user did not install for it.</summary>
public enum EditableSettingName
{
    UserName,
    UserEmail,
    CommitGpgSign,
    TagGpgSign,
    GpgFormat,
    UserSigningKey,
    PullRebase,
    PullFf,
    RebaseAutoStash,
    FetchPrune,
    PushDefault,
    PushAutoSetupRemote,
    PushFollowTags,
    InitDefaultBranch,
    MergeConflictStyle,
    RerereEnabled,
    DiffAlgorithm,
    CoreAutoCrlf,
    CoreFsync,
    CoreLongPaths,
}

/// <param name="Name">Names it in requests.</param>
/// <param name="Key">The key as git documents it.</param>
/// <param name="Choices">The values that Burl offers; empty when any text is one.</param>
/// <param name="Default">What git does when it is not set; <see langword="null"/> when that is no value.</param>
/// <param name="IsForAllOnly">It has no meaning in the config of one repository.</param>
public sealed record EditableSetting(EditableSettingName Name, string Key, IReadOnlyList<string> Choices, string? Default, bool IsForAllOnly = false)
{
    /// <summary>The key as git lists it. None of them has a subsection.</summary>
    public string ListedKey { get; } = Key.ToLowerInvariant();
}

/// <summary>A new value of a setting.</summary>
/// <param name="Name">The setting.</param>
/// <param name="Value">The value; <see langword="null"/> takes the setting out of the file.</param>
public sealed record SettingChange(EditableSettingName Name, string? Value);
