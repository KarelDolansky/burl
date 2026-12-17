using System.Text.RegularExpressions;

namespace Burl.Host.Features.Settings;

/// <summary>
/// The user's changes to the default keyboard shortcuts: command id → its key combinations, an empty list for a
/// command without one. The UI owns the commands and their defaults; commands it does not know are kept.
/// </summary>
/// <param name="Overrides">Only the commands whose combinations differ from their defaults.</param>
public sealed partial record KeyboardShortcuts(IReadOnlyDictionary<string, IReadOnlyList<string>> Overrides)
{
    public const int MaxCommands = 500;
    public const int MaxCombinationsPerCommand = 4;

    public static KeyboardShortcuts None { get; } = new(new Dictionary<string, IReadOnlyList<string>>());

    /// <returns>Why the overrides cannot be stored, or <see langword="null"/> when they are valid.</returns>
    public string? Validate()
    {
        if (Overrides is null)
        {
            return "The overrides are missing.";
        }

        if (Overrides.Count > MaxCommands)
        {
            return $"At most {MaxCommands} commands can have their own shortcuts.";
        }

        foreach (var (command, combinations) in Overrides)
        {
            if (!CommandId().IsMatch(command))
            {
                return $"'{command}' is not a command id.";
            }

            if (combinations is null)
            {
                return $"'{command}' has no list of shortcuts.";
            }

            if (combinations.Count > MaxCombinationsPerCommand)
            {
                return $"'{command}' has more than {MaxCombinationsPerCommand} shortcuts.";
            }

            foreach (var combination in combinations)
            {
                if (combination is null || !Combination().IsMatch(combination))
                {
                    return $"'{combination}' is not a key combination.";
                }
            }

            if (combinations.Distinct(StringComparer.Ordinal).Count() != combinations.Count)
            {
                return $"'{command}' lists a shortcut twice.";
            }
        }

        return null;
    }

    /// <summary>Dot-separated camel-case words, such as <c>tab.reopenClosed</c>.</summary>
    [GeneratedRegex(@"\A[a-z][a-zA-Z0-9]{0,31}(\.[a-z][a-zA-Z0-9]{0,31}){1,3}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CommandId();

    /// <summary>Modifiers in the order Ctrl, Alt, Shift, Meta, then one key as the UI names it.</summary>
    [GeneratedRegex(
        @"\A(Ctrl\+)?(Alt\+)?(Shift\+)?(Meta\+)?([A-Z0-9]|F([1-9]|1[0-9]|2[0-4])|Tab|Enter|Escape|Space|Backspace|Delete|Insert|Home|End|PageUp|PageDown|Up|Down|Left|Right|[,./;'`\[\]\\=-])\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex Combination();
}
