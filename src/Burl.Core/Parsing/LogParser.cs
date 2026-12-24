using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using Burl.Core.History;

namespace Burl.Core.Parsing;

/// <summary>
/// Parses <c>git log -z --format=<see cref="Format"/></c> (or <see cref="MessageFormat"/>): NUL-terminated fields per
/// commit (the <c>tformat</c> terminator is NUL with <c>-z</c>). A commit message cannot contain NUL.
/// </summary>
public static class LogParser
{
    /// <summary>
    /// Commit id, parent ids, author name and e-mail (as <c>.mailmap</c> maps them), raw date (<c>log.date</c> is
    /// <c>raw</c>), subject.
    /// </summary>
    public const string Format = "tformat:%H%x00%P%x00%aN%x00%aE%x00%ad%x00%s";

    /// <summary><see cref="Format"/> followed by the whole message.</summary>
    public const string MessageFormat = Format + "%x00%B";

    /// <summary>The number of NUL-terminated fields <see cref="Format"/> prints per commit.</summary>
    internal const int FieldCount = 6;

    private const int MessageFieldCount = FieldCount + 1;

    /// <exception cref="GitOutputException">The output is not NUL-terminated or has a partial commit.</exception>
    public static IReadOnlyList<CommitSummary> Parse(ReadOnlySpan<byte> output)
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
        if (fields.Length % FieldCount != 0)
        {
            throw new GitOutputException($"git log printed {fields.Length} fields, which is not a whole number of commits.");
        }

        var commits = new List<CommitSummary>(fields.Length / FieldCount);
        for (var i = 0; i < fields.Length; i += FieldCount)
        {
            commits.Add(ToSummary(fields.AsSpan(i, FieldCount)));
        }

        return commits;
    }

    /// <summary>Parses <c>git log -z --format=tformat:%H%x00%P</c>: each commit's id and parent ids.</summary>
    /// <exception cref="GitOutputException">The output is not NUL-terminated or has a partial commit.</exception>
    public static IReadOnlyList<(string Id, IReadOnlyList<string> Parents)> ParseParents(ReadOnlySpan<byte> output)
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
        if (fields.Length % 2 != 0)
        {
            throw new GitOutputException($"git log printed {fields.Length} fields, which is not a whole number of commits.");
        }

        var commits = new List<(string, IReadOnlyList<string>)>(fields.Length / 2);
        for (var i = 0; i < fields.Length; i += 2)
        {
            commits.Add((fields[i], fields[i + 1].Split(' ', StringSplitOptions.RemoveEmptyEntries)));
        }

        return commits;
    }

    /// <summary>Reads the output of <see cref="MessageFormat"/> commit by commit while git produces it.</summary>
    /// <exception cref="GitOutputException">The output ends inside a commit.</exception>
    public static async IAsyncEnumerable<CommitWithMessage> ReadWithMessagesAsync(
        Stream output,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(output);
        var pending = new ArrayBufferWriter<byte>();
        var fields = new List<string>(MessageFieldCount);
        var chunk = new byte[64 * 1024];
        int read;
        while ((read = await output.ReadAsync(chunk, cancellationToken)) > 0)
        {
            var span = chunk.AsSpan(0, read);
            var commits = new List<CommitWithMessage>();
            int end;
            while ((end = span.IndexOf((byte)0)) >= 0)
            {
                pending.Write(span[..end]);
                fields.Add(Encoding.UTF8.GetString(pending.WrittenSpan));
                pending.ResetWrittenCount();
                span = span[(end + 1)..];
                if (fields.Count == MessageFieldCount)
                {
                    commits.Add(new CommitWithMessage(ToSummary(fields.ToArray().AsSpan(0, FieldCount)), fields[FieldCount]));
                    fields.Clear();
                }
            }

            pending.Write(span);
            foreach (var commit in commits)
            {
                yield return commit;
            }
        }

        if (pending.WrittenCount > 0 || fields.Count > 0)
        {
            throw new GitOutputException("git log output ends inside a commit.");
        }
    }

    /// <summary>The commit that the <see cref="FieldCount"/> fields of <see cref="Format"/> describe.</summary>
    internal static CommitSummary ToSummary(ReadOnlySpan<string> fields) =>
        new(
            fields[0],
            fields[1].Split(' ', StringSplitOptions.RemoveEmptyEntries),
            fields[2],
            fields[3],
            CommitDate.Parse(fields[4]),
            fields[5]);
}

/// <summary>A commit of a history list with its whole message.</summary>
public sealed record CommitWithMessage(CommitSummary Summary, string Message);
