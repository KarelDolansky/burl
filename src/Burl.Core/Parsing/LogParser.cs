using System.Globalization;
using System.Text;
using Burl.Core.History;

namespace Burl.Core.Parsing;

/// <summary>
/// Parses <c>git log -z --format=<see cref="Format"/></c>: six NUL-terminated fields per commit (the <c>tformat</c>
/// terminator is NUL with <c>-z</c>).
/// </summary>
public static class LogParser
{
    /// <summary>Commit id, parent ids, author name, e-mail and strict ISO date, subject.</summary>
    public const string Format = "tformat:%H%x00%P%x00%an%x00%ae%x00%aI%x00%s";

    private const int FieldCount = 6;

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
            if (!DateTimeOffset.TryParseExact(fields[i + 4], "yyyy-MM-dd'T'HH:mm:ssK", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                throw new GitOutputException($"git log printed the date '{fields[i + 4]}', which is not a strict ISO 8601 date.");
            }

            commits.Add(new CommitSummary(
                fields[i],
                fields[i + 1].Split(' ', StringSplitOptions.RemoveEmptyEntries),
                fields[i + 2],
                fields[i + 3],
                date,
                fields[i + 5]));
        }

        return commits;
    }
}
