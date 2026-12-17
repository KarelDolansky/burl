namespace Burl.Host.Editor;

/// <summary>A known editor: how to find it and how to open a file at a line.</summary>
/// <param name="Id">Value of the <c>externalEditor.preset</c> setting.</param>
/// <param name="Name">Shown in the UI.</param>
/// <param name="IsTerminal">Runs inside a terminal emulator.</param>
/// <param name="Launchers">Executable names looked up on <c>PATH</c>.</param>
/// <param name="Arguments">Argument template with <c>{file}</c> and optionally <c>{line}</c>.</param>
/// <param name="WindowsLocations">Standard install locations on Windows; environment variables are expanded.</param>
/// <param name="FlatpakId">Flatpak application id, found through the exported launchers on Linux.</param>
public sealed record EditorPreset(
    string Id,
    string Name,
    bool IsTerminal,
    IReadOnlyList<string> Launchers,
    IReadOnlyList<string> Arguments,
    IReadOnlyList<string> WindowsLocations,
    string? FlatpakId)
{
    public bool HasLine => Arguments.Any(argument => argument.Contains(CommandTemplate.Line, StringComparison.Ordinal));
}

/// <summary>The editors Burl knows, GUI editors in detection order.</summary>
public static class EditorPresets
{
    public static IReadOnlyList<EditorPreset> All { get; } =
    [
        new(
            "vscode",
            "Visual Studio Code",
            IsTerminal: false,
            Launchers: ["code"],
            Arguments: ["--goto", "{file}:{line}"],
            WindowsLocations: [@"%LOCALAPPDATA%\Programs\Microsoft VS Code\Code.exe", @"%ProgramFiles%\Microsoft VS Code\Code.exe"],
            FlatpakId: "com.visualstudio.code"),
        new(
            "zed",
            "Zed",
            IsTerminal: false,
            Launchers: ["zed", "zeditor"],
            Arguments: ["{file}:{line}"],
            WindowsLocations: [@"%LOCALAPPDATA%\Programs\Zed\bin\zed.exe"],
            FlatpakId: "dev.zed.Zed"),
        new(
            "sublime",
            "Sublime Text",
            IsTerminal: false,
            Launchers: ["subl"],
            Arguments: ["{file}:{line}"],
            WindowsLocations: [@"%ProgramFiles%\Sublime Text\subl.exe", @"%ProgramFiles%\Sublime Text 3\subl.exe"],
            FlatpakId: "com.sublimetext.three"),
        new(
            "kate",
            "Kate",
            IsTerminal: false,
            Launchers: ["kate"],
            Arguments: ["--line", "{line}", "{file}"],
            WindowsLocations: [@"%ProgramFiles%\Kate\bin\kate.exe"],
            FlatpakId: "org.kde.kate"),
        new(
            "gnome-text-editor",
            "GNOME Text Editor",
            IsTerminal: false,
            Launchers: ["gnome-text-editor"],
            Arguments: ["{file}"],
            WindowsLocations: [],
            FlatpakId: "org.gnome.TextEditor"),
        new("vim", "Vim", IsTerminal: true, ["vim"], ["+{line}", "{file}"], [], null),
        new("nvim", "Neovim", IsTerminal: true, ["nvim"], ["+{line}", "{file}"], [], null),
        new("helix", "Helix", IsTerminal: true, ["hx", "helix"], ["{file}:{line}"], [], null),
        new("nano", "nano", IsTerminal: true, ["nano"], ["+{line}", "{file}"], [], null),
        new("emacs", "Emacs (terminal)", IsTerminal: true, ["emacs"], ["-nw", "+{line}", "{file}"], [], null),
    ];

    public static EditorPreset? Find(string id) =>
        All.FirstOrDefault(preset => preset.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
}
