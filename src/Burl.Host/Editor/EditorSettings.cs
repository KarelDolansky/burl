namespace Burl.Host.Editor;

/// <summary>The external editor settings; all empty means automatic detection.</summary>
/// <param name="Preset">Id of a known editor (<see cref="EditorPresets"/>).</param>
/// <param name="Command">Custom command template with <c>{file}</c> and optionally <c>{line}</c>, run directly.</param>
/// <param name="TerminalCommand">Terminal emulator for terminal editors, with a <c>{command}</c> word.</param>
public sealed record EditorSettings(string? Preset = null, string? Command = null, string? TerminalCommand = null)
{
    public static EditorSettings Default { get; } = new();

    /// <returns>Why the settings cannot be used, or <see langword="null"/> when they are valid.</returns>
    public string? Validate()
    {
        if (!string.IsNullOrWhiteSpace(Preset) && !string.IsNullOrWhiteSpace(Command))
        {
            return "Choose either a preset or a custom command, not both.";
        }

        if (!string.IsNullOrWhiteSpace(Preset) && EditorPresets.Find(Preset) is null)
        {
            return $"'{Preset}' is not a known editor.";
        }

        if (!string.IsNullOrWhiteSpace(Command) && ValidateTemplate(Command, CommandTemplate.File, "The editor command") is { } command)
        {
            return command;
        }

        return string.IsNullOrWhiteSpace(TerminalCommand)
            ? null
            : ValidateTemplate(TerminalCommand, CommandTemplate.Command, "The terminal command");
    }

    private static string? ValidateTemplate(string text, string placeholder, string subject)
    {
        CommandTemplate template;
        try
        {
            template = CommandTemplate.Parse(text);
        }
        catch (FormatException e)
        {
            return $"{subject} is invalid: {e.Message}";
        }

        var hasPlaceholder = placeholder == CommandTemplate.Command
            ? template.Arguments.Count(argument => argument == placeholder) == 1
            : template.Arguments.Any(argument => argument.Contains(placeholder, StringComparison.Ordinal));
        return hasPlaceholder ? null : $"{subject} needs {(placeholder == CommandTemplate.Command ? "one word" : "an argument with")} {placeholder}.";
    }
}
