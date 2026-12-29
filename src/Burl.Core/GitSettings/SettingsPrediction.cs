using Burl.Core.Parsing;

namespace Burl.Core.GitSettings;

/// <summary>
/// What git will read once a file is changed. git reads an included file in the place of the line that includes it, and the last
/// value of a setting holds, so the place of a new line decides whether it has an effect.
/// </summary>
/// <param name="file">The file that changes.</param>
/// <param name="entries">Everything that git reads now, in its order.</param>
internal sealed class SettingsPrediction(SettingsFile file, IReadOnlyList<ConfigEntry> entries)
{
    private readonly List<ConfigEntry> _entries = [.. entries];

    public IReadOnlyList<ConfigEntry> Entries => _entries;

    /// <summary>The settings in the file itself.</summary>
    public IEnumerable<ConfigEntry> Own => _entries.Where(file.Contains);

    /// <summary>Takes over a change of one setting that git made in a copy of the file.</summary>
    /// <param name="setting">The setting, which is there once at most.</param>
    /// <param name="value">Its value; <see langword="null"/> when it was taken out.</param>
    /// <param name="after">The settings in the copy.</param>
    /// <returns>Whether it is the only change.</returns>
    public bool Apply(EditableSetting setting, string? value, IReadOnlyList<ConfigEntry> after)
    {
        var place = _entries.FindIndex(entry => entry.Key == setting.ListedKey && file.Contains(entry));
        if (value is null)
        {
            _entries.RemoveAt(place);
        }
        else if (place >= 0)
        {
            _entries[place] = _entries[place] with { Value = value };
        }
        else
        {
            var own = _entries.Index().Where(entry => file.Contains(entry.Item)).Select(entry => entry.Index).ToList();
            var order = after.Index().FirstOrDefault(entry => entry.Item.Key == setting.ListedKey, (Index: -1, Item: null!)).Index;
            if (order < 0 || order > own.Count)
            {
                return false;
            }

            _entries.Insert(order < own.Count ? own[order] : EndOf(own), new ConfigEntry(file.Scope, file.Origin, setting.ListedKey, value));
        }

        return AreSame(Own, after);
    }

    /// <summary>The setting that holds instead of the one in the file, because git reads it later.</summary>
    /// <returns><see langword="null"/> when that of the file holds.</returns>
    public ConfigEntry? WhatHoldsInsteadOf(EditableSetting setting) =>
        _entries.LastOrDefault(entry => entry.Key == setting.ListedKey && file.IsInScope(entry)) is { } last && !file.Contains(last) ? last : null;

    /// <summary>Whether two lists have the same settings in the same order, wherever they come from.</summary>
    public static bool AreSame(IEnumerable<ConfigEntry> entries, IEnumerable<ConfigEntry> others) =>
        entries.Select(entry => (entry.Key, entry.Value)).SequenceEqual(others.Select(entry => (entry.Key, entry.Value)));

    /// <summary>Behind the last line of the file, and behind the file that this line includes.</summary>
    private int EndOf(List<int> own)
    {
        if (own.Count == 0)
        {
            return _entries.FindLastIndex(entry => entry.Scope == file.Scope || entry.Scope == GitScope.System || (entry.Scope == GitScope.User && file.Scope == GitScope.Repository)) + 1;
        }

        var end = own[^1] + 1;
        if (IsInclude(_entries[own[^1]].Key))
        {
            while (end < _entries.Count && _entries[end].Scope == file.Scope)
            {
                end++;
            }
        }

        return end;
    }

    private static bool IsInclude(string key) =>
        key == "include.path" || (key.StartsWith("includeif.", StringComparison.Ordinal) && key.EndsWith(".path", StringComparison.Ordinal));
}
