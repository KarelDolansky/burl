using System.Buffers;
using System.Globalization;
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
    /// <summary>Commit id, parent ids, author name, e-mail and strict ISO date, subject.</summary>
    public const string Format = "tformat:%H%x00%P%x00%an%x00%ae%x00%aI%x00%s";

    /// <summary><see cref="Format"/> followed by the whole message.</summary>
    public const string MessageFormat = Format + "%x00%B";

    /// <summary>The number of NUL-terminated fields <see cref="Format"/> prints per commit.</summary>
    internal const int FieldCount = 6;

    private const int MessageFieldCount = FieldCount + 1;

    /// <exception cref="GitOutputException">The output is not NUL-terminated, has a partial commit or a bad date.</exception>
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
    /// <exception cref="GitOutputException">The output ends inside a commit or has a bad date.</exception>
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
    /// <exception cref="GitOutputException">The date is not a strict ISO 8601 date.</exception>
    internal static CommitSummary ToSummary(ReadOnlySpan<string> fields)
    {
        if (!DateTimeOffset.TryParseExact(fields[4], "yyyy-MM-dd'T'HH:mm:ssK", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            throw new GitOutputException($"git log printed the date '{fields[4]}', which is not a strict ISO 8601 date.");
        }

        return new CommitSummary(
            fields[0],
            fields[1].Split(' ', StringSplitOptions.RemoveEmptyEntries),
            fields[2],
            fields[3],
            date,
            fields[5]);
    }
}

/// <summary>A commit of a history list with its whole message.</summary>
public sealed record CommitWithMessage(CommitSummary Summary, string Message);
