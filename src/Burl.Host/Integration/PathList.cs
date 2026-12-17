namespace Burl.Host.Integration;

/// <summary>Edits a Windows <c>PATH</c> value: entries separated by <c>;</c>, compared without case and trailing separators.</summary>
internal static class PathList
{
    private const char Separator = ';';

    /// <summary>The list with <paramref name="directory"/> appended, unchanged when it is already listed.</summary>
    public static string Add(string? list, string directory)
    {
        if (string.IsNullOrEmpty(list))
        {
            return directory;
        }

        if (list.Split(Separator).Any(entry => Same(entry, directory)))
        {
            return list;
        }

        return list.EndsWith(Separator) ? list + directory : list + Separator + directory;
    }

    /// <summary>The list without <paramref name="directory"/>; every other entry is kept as it was.</summary>
    public static string Remove(string? list, string directory)
    {
        if (string.IsNullOrEmpty(list))
        {
            return string.Empty;
        }

        var entries = list.Split(Separator);
        return entries.Any(entry => Same(entry, directory))
            ? string.Join(Separator, entries.Where(entry => !Same(entry, directory)))
            : list;
    }

    private static bool Same(string entry, string directory) =>
        string.Equals(Trim(entry), Trim(directory), StringComparison.OrdinalIgnoreCase);

    private static string Trim(string path) => path.Trim().Trim('"').TrimEnd('\\', '/');
}
