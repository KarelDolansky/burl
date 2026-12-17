using System.Text;
using Burl.Core.History;

namespace Burl.Core.Parsing;

/// <summary>
/// Parses <c>git log -z --format=<see cref="LogParser.Format"/> --name-status --follow</c>: the commit's fields, then its
/// name-status entry after a newline. <c>--follow</c> limits the entries to the followed file, so there is one per commit.
/// </summary>
public static class FileLogParser
{
    /// <exception cref="GitOutputException">The output is not NUL-terminated, a commit has no entry or a field is malformed.</exception>
    public static IReadOnlyList<FileRevision> Parse(ReadOnlySpan<byte> output)
    {
        if (output.IsEmpty)
        {
            return [];
        }

        if (output[^1] != 0)
        {
            throw new GitOutputException("git log output is not NUL-terminated.");
        }

        var fields = Encoding.UTF8.GetString(output[..^1]).Split('\0');
        var revisions = new List<FileRevision>();
        var i = 0;
        while (i < fields.Length)
        {
            if (fields.Length - i < LogParser.FieldCount + 2)
            {
                throw new GitOutputException("git log output ends inside a commit.");
            }

            var commit = LogParser.ToSummary(fields.AsSpan(i, LogParser.FieldCount));
            i += LogParser.FieldCount;
            if (!fields[i].StartsWith('\n'))
            {
                throw new GitOutputException($"git log printed no change of the file for {commit.Id}.");
            }

            fields[i] = fields[i][1..];
            var change = NameStatusParser.ReadEntry(fields, ref i);
            revisions.Add(new FileRevision(commit, change.Type, change.Path, change.OriginalPath));
        }

        return revisions;
    }
}
