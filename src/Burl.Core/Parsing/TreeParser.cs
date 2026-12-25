using System.Globalization;
using System.Text;
using Burl.Core.Files;

namespace Burl.Core.Parsing;

/// <summary>
/// Parses <c>git ls-tree -z -l</c>: <c>&lt;mode&gt; SP &lt;type&gt; SP &lt;id&gt; SP+ &lt;size&gt; TAB &lt;path&gt; NUL</c>, where
/// the size is <c>-</c> for trees and submodules and <c>BAD</c> for a blob that a partial clone never downloaded. Paths
/// are not quoted.
/// </summary>
public static class TreeParser
{
    /// <exception cref="GitOutputException">An entry is malformed or has an unknown mode.</exception>
    public static IReadOnlyList<TreeEntry> Parse(ReadOnlySpan<byte> output)
    {
        if (output.IsEmpty)
        {
            return [];
        }

        if (output[^1] != 0)
        {
            throw new GitOutputException("git ls-tree output is not NUL-terminated.");
        }

        var entries = new List<TreeEntry>();
        foreach (var record in Encoding.UTF8.GetString(output[..^1]).Split('\0'))
        {
            entries.Add(ParseEntry(record));
        }

        return entries;
    }

    private static TreeEntry ParseEntry(string record)
    {
        var tab = record.IndexOf('\t', StringComparison.Ordinal);
        if (tab < 0)
        {
            throw new GitOutputException($"git ls-tree entry '{record}' has no path.");
        }

        var fields = record[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var path = record[(tab + 1)..];
        if (fields.Length != 4 || path.Length == 0)
        {
            throw new GitOutputException($"git ls-tree entry '{record}' is malformed.");
        }

        var kind = fields[0] switch
        {
            "100644" or "100664" => TreeEntryKind.File,
            "100755" => TreeEntryKind.Executable,
            "120000" => TreeEntryKind.Symlink,
            "040000" => TreeEntryKind.Directory,
            "160000" => TreeEntryKind.Submodule,
            _ => throw new GitOutputException($"git ls-tree entry '{record}' has the unknown mode {fields[0]}."),
        };

        long? size = null;
        if (fields[3] is not ("-" or "BAD"))
        {
            size = long.TryParse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                ? value
                : throw new GitOutputException($"git ls-tree entry '{record}' has an invalid size.");
        }

        var slash = path.LastIndexOf('/');
        return new TreeEntry(slash < 0 ? path : path[(slash + 1)..], path, kind, fields[2], size);
    }
}
