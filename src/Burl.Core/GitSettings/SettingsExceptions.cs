namespace Burl.Core.GitSettings;

/// <summary>Burl did not change a setting, because it would not have been the only change, or not have had the effect.</summary>
public sealed class SettingNotChangedException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Burl has changed a config file, but could neither check the change nor take it back.</summary>
/// <param name="reason">Why the change has to go back.</param>
/// <param name="file">The config file.</param>
/// <param name="copy">The file as it was; null when there was none.</param>
/// <param name="inner">Why it could not go back.</param>
public sealed class SettingsNotPutBackException(string reason, string file, string? copy, Exception inner)
    : Exception(
        $"{reason} Burl could not bring the earlier file back, so '{file}' is not as it was before. "
        + (copy is null ? "There was no such file before the change." : $"The earlier file is in '{copy}'."),
        inner);

/// <summary>A change of settings cannot be undone.</summary>
public sealed class SettingsUndoException(string message) : Exception(message);
