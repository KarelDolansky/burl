namespace Burl.Core.GitSettings;

/// <summary>Burl did not change a setting, because it would not have been the only change, or not have had the effect.</summary>
public sealed class SettingNotChangedException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>A change of settings cannot be undone.</summary>
public sealed class SettingsUndoException(string message) : Exception(message);
