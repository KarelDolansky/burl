using System.Text;
using Burl.Core.Stashes;

namespace Burl.Core.Parsing;

/// <summary>
/// Parses <c>git stash list -z --format=<see cref="Format"/></c>: the fields of <see cref="LogParser.Format"/>, then the
/// reflog selector and message, each NUL-terminated. A stash message cannot contain NUL.
/// </summary>
public static class StashParser
{
    /// <summary><see cref="LogParser.Format"/>, the reflog selector (<c>stash@{0}</c>) and the reflog message.</summary>
    public const string Format = LogParser.Format + "%x00%gd%x00%gs";

    private const int FieldCount = LogParser.FieldCount + 2;

    /// <exception cref="GitOutputException">The output is not NUL-terminated, has a partial stash or a stash that is no stash commit.</exception>
    public static IReadOnlyList<StashEntry> Parse(ReadOnlySpan<byte> output)
    {
        if (output.IsEmpty)
        {
            return [];
        }

        if (output[^1] != 0)
        {
            throw new GitOutputException("git stash list output is not NUL-terminated.");
        }

        var fields = Encoding.UTF8.GetString(output[..^1]).Split('\0');
        if (fields.Length % FieldCount != 0)
        {
            throw new GitOutputException($"git stash list printed {fields.Length} fields, which is not a whole number of stashes.");
        }

        var stashes = new List<StashEntry>(fields.Length / FieldCount);
        for (var i = 0; i < fields.Length; i += FieldCount)
        {
            var commit = LogParser.ToSummary(fields.AsSpan(i, LogParser.FieldCount));
            if (commit.Parents.Count is < 2 or > 3)
            {
                throw new GitOutputException($"The stash {fields[i + LogParser.FieldCount]} has {commit.Parents.Count} parents; a stash commit has two or three.");
            }

            stashes.Add(new StashEntry(
                fields[i + LogParser.FieldCount],
                fields[i + LogParser.FieldCount + 1],
                commit,
                commit.Parents.Count == 3 ? commit.Parents[2] : null,
                IsListed: true));
        }

        return stashes;
    }
}
