using System.Globalization;
using System.Text;
using Burl.Core.Diff;

namespace Burl.Core.Parsing;

/// <summary>
/// Parses <c>git diff --name-status -z</c>: a status field, then one path, or two for a rename or copy (old, new).
/// Every field is NUL-terminated; paths are not quoted.
/// </summary>
public static class NameStatusParser
{
    /// <exception cref="GitOutputException">The output has an unknown status or a missing path.</exception>
    public static IReadOnlyList<ChangedFile> Parse(ReadOnlySpan<byte> output)
    {
        if (output.IsEmpty)
        {
            return [];
        }

        if (output[^1] != 0)
        {
            throw new GitOutputException("git diff --name-status output is not NUL-terminated.");
        }

        var fields = Encoding.UTF8.GetString(output[..^1]).Split('\0');
        var files = new List<ChangedFile>();
        var i = 0;
        while (i < fields.Length)
        {
            var status = fields[i++];
            if (status.Length == 0)
            {
                throw new GitOutputException("git diff --name-status output has an empty status.");
            }

            var type = status[0] switch
            {
                'A' => ChangeType.Added,
                'C' => ChangeType.Copied,
                'D' => ChangeType.Deleted,
                'M' => ChangeType.Modified,
                'R' => ChangeType.Renamed,
                'T' => ChangeType.TypeChanged,
                'U' => ChangeType.Unmerged,
                _ => throw new GitOutputException($"Unknown git diff status '{status}'."),
            };

            if (type is ChangeType.Renamed or ChangeType.Copied)
            {
                var similarity = int.TryParse(status.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : (int?)null;
                files.Add(new ChangedFile(type, Field(fields, i + 1, status), Field(fields, i, status), similarity));
                i += 2;
            }
            else
            {
                files.Add(new ChangedFile(type, Field(fields, i, status)));
                i += 1;
            }
        }

        return files;
    }

    private static string Field(string[] fields, int index, string status) =>
        index < fields.Length && fields[index].Length > 0
            ? fields[index]
            : throw new GitOutputException($"git diff status '{status}' has no path.");
}
