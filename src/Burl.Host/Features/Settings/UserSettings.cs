using System.ComponentModel.DataAnnotations;
using Burl.Core.Diff;
using Burl.Host.Editor;

namespace Burl.Host.Features.Settings;

/// <summary>Colour scheme of the UI.</summary>
public enum ThemePreference
{
    /// <summary>Follow the operating system.</summary>
    System,
    Light,
    Dark,
}

/// <summary>Colours of the dark scheme.</summary>
public enum DarkTheme
{
    /// <summary>Neutral greys.</summary>
    Graphite,

    /// <summary>Blue-grey chrome around neutral code.</summary>
    Slate,
}

/// <summary>Whether the UI uses the high-contrast colours.</summary>
public enum ContrastPreference
{
    /// <summary>Follow the operating system.</summary>
    System,
    Standard,
    High,
}

/// <summary>The colour of focus, selection and primary buttons in the standard-contrast themes.</summary>
public enum AccentColor
{
    Blue,
    Teal,
    Green,
    Violet,
    Orange,
    Pink,
}

/// <summary>Height and padding of rows and pane headers.</summary>
public enum Density
{
    Compact,
    Comfortable,
}

/// <summary>Layout of the diff viewer.</summary>
public enum DiffLayout
{
    SideBySide,
    Unified,
}

/// <summary>Which parts of a changed line pair the diff viewer highlights.</summary>
public enum IntralineHighlight
{
    Words,
    Characters,
    Lines,
    None,
}

/// <summary>How the Changes view lists paths.</summary>
public enum ChangeListLayout
{
    /// <summary>One row per path, with its directory beside the name.</summary>
    Flat,

    /// <summary>Paths nested under their directories.</summary>
    Tree,
}

/// <summary>
/// Choices the user makes in the UI. Properties missing from an older settings file keep their defaults.
/// </summary>
public sealed record Preferences
{
    public const int MaxContextLines = 100;
    public const double MinCodeFontSize = 8;
    public const double MaxCodeFontSize = 32;
    public const int MaxCodeFontLength = 200;
    public const double MinUiFontSize = 11;
    public const double MaxUiFontSize = 18;

    public static Preferences Default { get; } = new();

    /// <summary>Colour scheme.</summary>
    public ThemePreference Theme { get; init; } = ThemePreference.System;

    /// <summary>Colours used whenever the scheme is dark.</summary>
    public DarkTheme DarkTheme { get; init; } = DarkTheme.Graphite;

    /// <summary>High-contrast colours, which replace those of the scheme, the dark theme and the accent.</summary>
    public ContrastPreference Contrast { get; init; } = ContrastPreference.System;

    /// <summary>Accent of the standard-contrast themes.</summary>
    public AccentColor AccentColor { get; init; } = AccentColor.Blue;

    /// <summary>Compact or comfortable rows.</summary>
    public Density Density { get; init; } = Density.Compact;

    /// <summary>Font size of the UI in CSS pixels; rows grow with it.</summary>
    [Range(MinUiFontSize, MaxUiFontSize)]
    public double UiFontSize { get; init; } = 12.5;

    /// <summary>CSS font family of code (diffs, previews, annotate); empty for the built-in monospace fonts.</summary>
    [MaxLength(MaxCodeFontLength)]
    public string CodeFont { get; init; } = string.Empty;

    /// <summary>Font size of code in CSS pixels.</summary>
    [Range(MinCodeFontSize, MaxCodeFontSize)]
    public double CodeFontSize { get; init; } = 12.5;

    /// <summary>Side by side or unified.</summary>
    public DiffLayout DiffLayout { get; init; } = DiffLayout.SideBySide;

    /// <summary>Intra-line highlighting of modified lines.</summary>
    public IntralineHighlight Highlight { get; init; } = IntralineHighlight.Words;

    /// <summary>Whitespace changes git ignores when computing hunks.</summary>
    public WhitespaceMode Whitespace { get; init; } = WhitespaceMode.None;

    /// <summary>Fold unchanged regions longer than twice the context.</summary>
    public bool CollapseUnchanged { get; init; } = true;

    /// <summary>Unchanged lines kept visible around each change when collapsing.</summary>
    [Range(0, MaxContextLines)]
    public int ContextLines { get; init; } = 4;

    /// <summary>Scroll both sides together.</summary>
    public bool SyncScroll { get; init; } = true;

    public bool WordWrap { get; init; }

    public bool SyntaxHighlighting { get; init; } = true;

    /// <summary>Flat list or directory tree in the Changes view.</summary>
    public ChangeListLayout ChangeListLayout { get; init; } = ChangeListLayout.Flat;

    /// <summary>Annotate gutter: the author of each group of lines.</summary>
    public bool AnnotateAuthor { get; init; } = true;

    /// <summary>Annotate gutter: the author date of each group of lines.</summary>
    public bool AnnotateDate { get; init; } = true;

    /// <summary>Annotate gutter: the short commit id of each group of lines.</summary>
    public bool AnnotateCommit { get; init; }

    /// <summary>Fetch the open repositories every few minutes; off unless the user turns it on, because it contacts their remotes.</summary>
    public bool FetchInBackground { get; init; }

    /// <summary>Look for a newer release at startup and every few hours (installed builds only).</summary>
    public bool CheckForUpdates { get; init; } = true;

    /// <summary>In a Wayland session, open the window through X11 from the next start, which lets Burl put it back on its monitor.</summary>
    public bool RememberMonitor { get; init; }
}

/// <summary>The settings file. Properties missing from an older file keep their defaults.</summary>
internal sealed record UserSettings
{
    public Preferences Preferences { get; init; } = Preferences.Default;

    public EditorSettings Editor { get; init; } = EditorSettings.Default;

    /// <summary>Changes to the default keyboard shortcuts.</summary>
    public KeyboardShortcuts KeyboardShortcuts { get; init; } = KeyboardShortcuts.None;

    /// <summary>Repository directories, most recently opened first.</summary>
    public IReadOnlyList<string> RecentRepositories { get; init; } = [];

    /// <summary>Repositories the user saved to open again, local paths or locations on servers, in the order saved.</summary>
    public IReadOnlyList<string> SavedRepositories { get; init; } = [];

    /// <summary>Favourite branches of each repository.</summary>
    public IReadOnlyList<RepositoryFavourites> Favourites { get; init; } = [];

    /// <summary>Common git directories of repositories shared with another system in which the user keeps git's default file check.</summary>
    public IReadOnlyList<string> KeptFileChecks { get; init; } = [];

    public GitHubSettings GitHub { get; init; } = GitHubSettings.Default;
}

/// <summary>How Burl signs in to github.com.</summary>
/// <param name="UseCliSignIn">Without a sign-in of its own, Burl uses the token of the GitHub CLI; off after the user signed out.</param>
internal sealed record GitHubSettings(bool UseCliSignIn)
{
    public static readonly GitHubSettings Default = new(UseCliSignIn: true);
}

/// <summary>Refs the user marked as favourite in one repository.</summary>
/// <param name="Repository">The repository's common git directory, shared by its worktrees.</param>
/// <param name="Refs">Full ref names (<c>refs/heads/main</c>), in the order they were marked.</param>
internal sealed record RepositoryFavourites(string Repository, IReadOnlyList<string> Refs);
