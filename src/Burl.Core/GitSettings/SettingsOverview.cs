namespace Burl.Core.GitSettings;

/// <summary>Where a setting comes from.</summary>
public enum SettingOrigin
{
    /// <summary>It is not set, so git does what it does by default.</summary>
    Default,

    /// <summary>The config of the computer.</summary>
    System,

    /// <summary>The user's config, for all repositories.</summary>
    AllRepositories,

    /// <summary>The config of the repository, or of one of its worktrees.</summary>
    Repository,
}

/// <param name="Value">The value; that of git when it is not set, and <see langword="null"/> when git has none either.</param>
/// <param name="Origin">Where it comes from.</param>
/// <param name="File">The file that has it.</param>
public sealed record SettingValue(string? Value, SettingOrigin Origin, string? File);

/// <summary>A setting that Burl changes.</summary>
/// <param name="Name">Names it in requests.</param>
/// <param name="Key">The key as git documents it.</param>
/// <param name="Choices">The values to choose from; empty when any text is one.</param>
/// <param name="Current">What holds.</param>
/// <param name="Otherwise">What holds without the value in the file that Burl changes; <see langword="null"/> when that file does not have the setting.</param>
/// <param name="IsFromFile">What holds comes from the file that Burl changes.</param>
public sealed record EditableSettingState(EditableSettingName Name, string Key, IReadOnlyList<string> Choices, SettingValue Current, SettingValue? Otherwise, bool IsFromFile);

/// <summary>Any setting that git reads.</summary>
/// <param name="Key">The key as git lists it, without credentials.</param>
/// <param name="Value">The value without credentials, and of a command only the program when the rest can have some; <see langword="null"/> when it is hidden as a whole.</param>
/// <param name="Origin">Where it comes from.</param>
/// <param name="File">The file that has it.</param>
/// <param name="IsOverridden">A later one of the same name holds instead.</param>
/// <param name="RunsProgram">It makes git run a program.</param>
public sealed record ListedSetting(string Key, string? Value, SettingOrigin Origin, string? File, bool IsOverridden, bool RunsProgram);

/// <summary>The settings of git, for all repositories or as they hold in one.</summary>
/// <param name="File">The file that Burl changes; <see langword="null"/> when it changes none.</param>
/// <param name="Editable">The settings that Burl changes.</param>
/// <param name="All">Everything that git reads, in its order.</param>
public sealed record SettingsOverview(string? File, IReadOnlyList<EditableSettingState> Editable, IReadOnlyList<ListedSetting> All);

/// <summary>What a change did.</summary>
/// <param name="Id">Names the change in the undo request; <see langword="null"/> when everything was as wanted already.</param>
/// <param name="LostComments">Comments behind the value, which git drops when it writes the line.</param>
public sealed record SettingsChanged(string? Id, IReadOnlyList<string> LostComments);
