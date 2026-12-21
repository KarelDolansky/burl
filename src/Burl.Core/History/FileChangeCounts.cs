using Burl.Core.Diff;
using Burl.Core.Parsing;

namespace Burl.Core.History;

/// <summary>Joins the files of <c>--name-status -z</c> with the line counts of <c>--numstat -z</c> for the same comparison.</summary>
internal static class FileChangeCounts
{
    /// <exception cref="GitOutputException">The counts list a path twice.</exception>
    public static IReadOnlyList<CommitFileChange> Join(IReadOnlyList<ChangedFile> files, ReadOnlySpan<byte> numstat)
    {
        var counts = new Dictionary<string, LineCounts>(StringComparer.Ordinal);
        foreach (var count in NumstatParser.Parse(numstat))
        {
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
