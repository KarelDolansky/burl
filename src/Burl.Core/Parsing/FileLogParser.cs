using System.Runtime.CompilerServices;
using Burl.Core.History;

namespace Burl.Core.Parsing;

/// <summary>
/// Parses <c>git log -z --format=<see cref="LogParser.Format"/> --name-status --follow</c>: the commit's fields, then its
/// name-status entry after a newline. <c>--follow</c> limits the entries to the followed file, so there is one per commit.
/// </summary>
public static class FileLogParser
{
    /// <summary>Reads the output commit by commit while git produces it.</summary>
    /// <exception cref="GitOutputException">The output is not NUL-terminated, a commit has no entry or a field is malformed.</exception>
    public static async IAsyncEnumerable<FileRevision> ReadAsync(Stream output, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(output);
        var commit = new List<string>(LogParser.FieldCount);
        var entry = new List<string>();
        await foreach (var field in NulFieldReader.ReadAsync(output, cancellationToken))
        {
            if (commit.Count < LogParser.FieldCount)
            {
                commit.Add(field);
                continue;
            }

            if (entry.Count == 0 && !field.StartsWith('\n'))
            {
                throw new GitOutputException($"git log printed no change of the file for {commit[0]}.");
            }

            entry.Add(entry.Count == 0 ? field[1..] : field);
            if (entry.Count == NameStatusParser.FieldCount(entry[0]))
            {
                var index = 0;
                var change = NameStatusParser.ReadEntry([.. entry], ref index);
                yield return new FileRevision(LogParser.ToSummary(commit.ToArray()), change.Type, change.Path, change.OriginalPath);
                commit.Clear();
                entry.Clear();
            }
        }

        if (commit.Count > 0)
        {
            throw new GitOutputException("git log output ends inside a commit.");
        }
    }
}
