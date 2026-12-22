using Burl.Core.Processes;

namespace Burl.Host.Editor;

/// <summary>Where the editor came from, in resolution order.</summary>
public enum EditorSource
{
    Setting,
    Environment,
    Detected,
    SystemDefault,
}

/// <summary>How files are opened.</summary>
/// <param name="Name">Shown in the UI.</param>
/// <param name="Source">Which resolution step chose it.</param>
/// <param name="Command">
/// The command with an absolute executable; <see langword="null"/> for the Windows default application.
/// </param>
/// <param name="IsTerminal">The command runs inside a terminal emulator.</param>
/// <param name="Problem">Why the configured editor cannot be used; <see langword="null"/> when it can.</param>
public sealed record ResolvedEditor(string Name, EditorSource Source, CommandTemplate? Command, bool IsTerminal, string? Problem)
{
    public bool SupportsLine => Command?.HasLine ?? false;
}

/// <summary>The terminal emulator for terminal editors.</summary>
/// <param name="Name">Shown in the UI.</param>
/// <param name="Command">
/// Terminal command with an absolute executable and a <c>{command}</c> word; <see langword="null"/> on Windows,
/// where a console program started on its own gets a window of the system's default terminal.
/// </param>
/// <param name="Problem">Why no terminal can be used; <see langword="null"/> when one can.</param>
public sealed record ResolvedTerminal(string Name, CommandTemplate? Command, string? Problem);

/// <summary>Resolves the external editor (plan 4.11): setting, then <c>$VISUAL</c>/<c>$EDITOR</c>, then detection.</summary>
public sealed class EditorResolver(ISystemEnvironment environment, ExecutableLocator locator)
{
    private static readonly (string Executable, string[] Arguments)[] LinuxTerminals =
    [
        ("xdg-terminal-exec", ["--", CommandTemplate.Command]),
        ("ptyxis", ["--", CommandTemplate.Command]),
        ("kgx", ["--", CommandTemplate.Command]),
        ("gnome-terminal", ["--", CommandTemplate.Command]),
        ("konsole", ["-e", CommandTemplate.Command]),
        ("xfce4-terminal", ["-x", CommandTemplate.Command]),
        ("x-terminal-emulator", ["-e", CommandTemplate.Command]),
    ];

    public ResolvedEditor Resolve(EditorSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.Command))
        {
            var template = CommandTemplate.Parse(settings.Command);
            var name = Path.GetFileNameWithoutExtension(template.Executable);
            return LocateExecutable(template.Executable) is { } executable
                ? new ResolvedEditor(name, EditorSource.Setting, template with { Executable = executable }, IsTerminal: false, Problem: null)
                : new ResolvedEditor(name, EditorSource.Setting, null, IsTerminal: false, Unusable(template.Executable));
        }

        if (!string.IsNullOrWhiteSpace(settings.Preset) && EditorPresets.Find(settings.Preset) is { } chosen)
        {
            return Locate(chosen) is { } executable
                ? FromPreset(chosen, executable, EditorSource.Setting)
                : new ResolvedEditor(chosen.Name, EditorSource.Setting, null, chosen.IsTerminal, $"{chosen.Name} was not found.");
        }

        foreach (var variable in (string[])["VISUAL", "EDITOR"])
        {
            if (FromVariable(environment.GetVariable(variable)) is { } named)
            {
                return named;
            }
        }

        foreach (var preset in EditorPresets.All.Where(preset => !preset.IsTerminal))
        {
            if (Locate(preset) is { } executable)
            {
                return FromPreset(preset, executable, EditorSource.Detected);
            }
        }

        return SystemDefault();
    }

    public ResolvedTerminal ResolveTerminal(EditorSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.TerminalCommand))
        {
            var template = CommandTemplate.Parse(settings.TerminalCommand);
            var name = Path.GetFileNameWithoutExtension(template.Executable);
            return LocateExecutable(template.Executable) is { } executable
                ? new ResolvedTerminal(name, template with { Executable = executable }, null)
                : new ResolvedTerminal(name, null, Unusable(template.Executable));
        }

        if (environment.IsWindows)
        {
            return new ResolvedTerminal("System default terminal", null, null);
        }

        var kde = environment.GetVariable("XDG_CURRENT_DESKTOP")?.Contains("KDE", StringComparison.OrdinalIgnoreCase) == true;
        var candidates = kde
            ? LinuxTerminals.OrderBy(terminal => terminal.Executable switch { "xdg-terminal-exec" => 0, "konsole" => 1, _ => 2 })
            : LinuxTerminals.AsEnumerable();
        foreach (var (name, arguments) in candidates)
        {
            if (locator.FindOnPath(name) is { } executable)
            {
                return new ResolvedTerminal(name, new CommandTemplate(executable, arguments), null);
            }
        }

        return new ResolvedTerminal("Terminal", null, "No terminal emulator was found; set a terminal command.");
    }

    /// <summary>A launcher on <c>PATH</c>, then the standard install locations.</summary>
    public string? Locate(EditorPreset preset)
    {
        foreach (var launcher in preset.Launchers)
        {
            if (locator.FindOnPath(launcher) is { } found)
            {
                return found;
            }
        }

        if (environment.IsWindows)
        {
            return locator.FindFirst(preset.WindowsLocations.Select(location => location.Replace('\\', Path.DirectorySeparatorChar)));
        }

        return preset.FlatpakId is { } id ? locator.FindFirst(FlatpakLaunchers(id)) : null;
    }

    private IEnumerable<string> FlatpakLaunchers(string id)
    {
        yield return Path.Combine("/var/lib/flatpak/exports/bin", id);
        var dataHome = environment.GetVariable("XDG_DATA_HOME") is { Length: > 0 } xdg
            ? xdg
            : environment.GetVariable("HOME") is { Length: > 0 } home ? Path.Combine(home, ".local", "share") : null;
        if (dataHome is not null)
        {
            yield return Path.Combine(dataHome, "flatpak", "exports", "bin", id);
        }
    }

    /// <summary>A GUI editor named by <c>$VISUAL</c> or <c>$EDITOR</c>; terminal editors there are skipped.</summary>
    private ResolvedEditor? FromVariable(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        CommandTemplate named;
        try
        {
            named = CommandTemplate.Parse(value);
        }
        catch (FormatException)
        {
            return null;
        }

        var launcher = Path.GetFileNameWithoutExtension(named.Executable);
        var preset = EditorPresets.All.FirstOrDefault(candidate =>
            !candidate.IsTerminal && candidate.Launchers.Contains(launcher, StringComparer.OrdinalIgnoreCase));
        return preset is not null && LocateExecutable(named.Executable) is { } executable
            ? FromPreset(preset, executable, EditorSource.Environment)
            : null;
    }

    private string? LocateExecutable(string executable) =>
        Path.IsPathFullyQualified(executable)
            ? locator.IsRunnable(executable) ? executable : null
            : executable.IndexOfAny(['/', '\\']) < 0 ? locator.FindOnPath(executable) : null;

    private string Unusable(string executable) =>
        environment.IsWindows && File.Exists(executable)
            ? $"'{executable}' cannot be used: only .exe and .com files are started, because a batch file passes file names through cmd.exe."
            : $"'{executable}' was not found.";

    private ResolvedEditor SystemDefault()
    {
        if (environment.IsWindows)
        {
            return new ResolvedEditor("System default application", EditorSource.SystemDefault, null, IsTerminal: false, Problem: null);
        }

        return locator.FindOnPath("xdg-open") is { } xdgOpen
            ? new ResolvedEditor("System default application", EditorSource.SystemDefault, new CommandTemplate(xdgOpen, [CommandTemplate.File]), IsTerminal: false, Problem: null)
            : new ResolvedEditor("System default application", EditorSource.SystemDefault, null, IsTerminal: false, "No editor was found and xdg-open is not installed.");
    }

    private static ResolvedEditor FromPreset(EditorPreset preset, string executable, EditorSource source) =>
        new(preset.Name, source, new CommandTemplate(executable, preset.Arguments), preset.IsTerminal, Problem: null);
}
