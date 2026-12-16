namespace Burl.Host.Features.Settings;

/// <summary>Colour scheme of the UI.</summary>
public enum ThemePreference
{
    /// <summary>Follow the operating system.</summary>
    System,
    Light,
    Dark,
}

/// <summary>Choices the user makes in the UI.</summary>
/// <param name="Theme">Colour scheme.</param>
public sealed record Preferences(ThemePreference Theme)
{
    public static Preferences Default { get; } = new(ThemePreference.System);
}

/// <summary>The settings file. Properties missing from an older file keep their defaults.</summary>
internal sealed record UserSettings
{
    public Preferences Preferences { get; init; } = Preferences.Default;

    /// <summary>Repository directories, most recently opened first.</summary>
    public IReadOnlyList<string> RecentRepositories { get; init; } = [];
}
