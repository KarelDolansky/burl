namespace Burl.Core.Ssh;

/// <summary>Paths on a POSIX server, independent of the separator of the machine Burl runs on.</summary>
public static class PosixPath
{
    /// <summary>
    /// <paramref name="path"/> as an absolute path: kept when absolute, else joined to <paramref name="directory"/>;
    /// <c>.</c> and <c>..</c> segments are removed.
    /// </summary>
    public static string Resolve(string directory, string path)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(path);
        var joined = path.StartsWith('/') ? path : directory + "/" + path;
        var segments = new List<string>();
        foreach (var segment in joined.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == "..")
            {
                if (segments.Count > 0)
                {
                    segments.RemoveAt(segments.Count - 1);
                }
            }
            else if (segment != ".")
            {
                segments.Add(segment);
            }
        }

        return "/" + string.Join('/', segments);
    }
}
