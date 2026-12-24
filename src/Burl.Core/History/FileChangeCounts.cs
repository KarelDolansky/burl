using System.Text;
using Burl.Core.Diff;
using Burl.Core.Parsing;

namespace Burl.Core.History;

/// <summary>
/// Parses <c>--raw --numstat -z</c>, which lists the changed files twice in one read: first each as
/// <c>:&lt;modes&gt; &lt;ids&gt; &lt;status&gt;</c> with its paths, then each with its line counts.
/// </summary>
internal static class FileChangeCounts
{
    /// <summary>The arguments that make git print it, with renames detected; full ids, because short ones take time.</summary>
    public static readonly string[] Arguments = ["--raw", "--numstat", "--no-abbrev", "-z", "-M"];

    /// <exception cref="GitOutputException">The output is malformed, or the counts list a path twice.</exception>
    public static IReadOnlyList<CommitFileChange> Parse(ReadOnlySpan<byte> output)
    {
        if (output.IsEmpty)
        {
            return [];
        }

        if (output[^1] != 0)
        {
            throw new GitOutputException("git --raw --numstat output is not NUL-terminated.");
        }

        var fields = Encoding.UTF8.GetString(output[..^1]).Split('\0');
        var files = new List<ChangedFile>();
        var index = 0;
        while (index < fields.Length && fields[index].StartsWith(':'))
        {
            fields[index] = fields[index][(fields[index].LastIndexOf(' ') + 1)..];
            files.Add(NameStatusParser.ReadEntry(fields, ref index));
        }

        var counts = new Dictionary<string, LineCounts>(StringComparer.Ordinal);
        while (index < fields.Length)
        {
            var count = NumstatParser.ReadEntry(fields, ref index);
            if (!counts.TryAdd(count.Path, count))
            {
                throw new GitOutputException($"git --numstat listed '{count.Path}' twice.");
            }
        }

        return
        [
            .. files.Select(file =>
            {
                var count = counts.GetValueOrDefault(file.Path);
                return new CommitFileChange(file.Type, file.Path, file.OriginalPath, file.Similarity, count?.Additions, count?.Deletions);
            }),
        ];
    }
}
