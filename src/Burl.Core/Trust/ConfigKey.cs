namespace Burl.Core.Trust;

/// <summary>Reads canonical config keys (<c>section[.subsection].variable</c>) and git's boolean words.</summary>
internal static class ConfigKey
{
    public static (string Section, string? Subsection, string Variable) Split(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        var first = key.IndexOf('.', StringComparison.Ordinal);
        var last = key.LastIndexOf('.');
        return first == last
            ? (key[..Math.Max(first, 0)], null, key[(last + 1)..])
            : (key[..first], key[(first + 1)..last], key[(last + 1)..]);
    }

    public static bool IsBoolean(string value) =>
        value.ToUpperInvariant() is "TRUE" or "FALSE" or "YES" or "NO" or "ON" or "OFF" or "1" or "0";
}
