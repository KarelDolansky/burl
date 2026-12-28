using System.Text;
using System.Text.RegularExpressions;
using Burl.Core.Parsing;

namespace Burl.Core.Repair;

/// <summary>
/// Makes commits again from what git notes beside them: the reflog has the parent, the committer with the time and the
/// subject, and the file COMMIT_EDITMSG the whole last message. The id tells whether it is the same commit. A signature
/// is nowhere else, so a signed commit does not come back.
/// </summary>
/// <param name="moves">The entries of the reflogs, newest first.</param>
/// <param name="lastMessage">COMMIT_EDITMSG, each byte as one character; empty without one.</param>
/// <param name="trees">The root directories that the commits may have.</param>
/// <param name="readCommitAsync">Reads another commit, each byte as one character; <see langword="null"/> when git cannot.</param>
internal sealed partial class RecordedCommits(
    IReadOnlyList<ReflogEntry> moves,
    string lastMessage,
    IReadOnlyList<string> trees,
    Func<string, Task<string?>> readCommitAsync)
{
    private const string Author = "author ";
    private const string Parent = "parent ";

    /// <summary>The commits that were made, the last ones of each reflog first.</summary>
    public IEnumerable<string> Ids => moves.Where(move => Commit().IsMatch(move.Message)).Select(move => move.New);

    /// <summary>The first line of the message of a commit; <see langword="null"/> when no reflog has it.</summary>
    public string? SubjectOf(string id) =>
        moves.Where(move => move.New == id).Select(move => Commit().Match(move.Message)).FirstOrDefault(match => match.Success) is { } match
            ? Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(match.Groups["subject"].Value))
            : null;

    /// <summary>The commit with an id; <see langword="null"/> when it cannot be made again.</summary>
    public async Task<RebuiltObject?> FindAsync(string id)
    {
        foreach (var move in moves.Where(move => move.New == id).Distinct())
        {
            if (Commit().Match(move.Message) is not { Success: true } match
                || await HeadersOfAsync(move, match.Groups["kind"].Value) is not { } headers)
            {
                continue;
            }

            foreach (var message in MessagesOf(match.Groups["subject"].Value))
            {
                foreach (var tree in trees)
                {
                    var commit = RebuiltObject.Of("commit", Encoding.Latin1.GetBytes($"tree {tree}\n{headers}\n{message}"), id.Length);
                    if (commit.Id == id)
                    {
                        return commit;
                    }
                }
            }
        }

        return null;
    }

    /// <summary>What comes between the directory and the message. An amended commit keeps the author and the parents.</summary>
    private async Task<string?> HeadersOfAsync(ReflogEntry move, string kind)
    {
        var committer = $"committer {move.Who}\n";
        switch (kind)
        {
            case "":
                return $"{Parent}{move.Old}\n{Author}{move.Who}\n{committer}";
            case "initial":
                return $"{Author}{move.Who}\n{committer}";
            default:
                var amended = await readCommitAsync(move.Old);
                return amended is null
                    ? null
                    : string.Concat(amended.Split('\n').TakeWhile(line => line.Length > 0).Where(IsKept).Select(line => line + '\n')) + committer;
        }

        static bool IsKept(string line) => line.StartsWith(Parent, StringComparison.Ordinal) || line.StartsWith(Author, StringComparison.Ordinal);
    }

    private IEnumerable<string> MessagesOf(string subject)
    {
        var withoutRest = Scissors().Split(lastMessage, 2)[0];
        return new[]
            {
                Clean(lastMessage.Split('\n')),
                Clean(withoutRest.Split('\n').Where(line => !line.StartsWith('#'))),
                lastMessage,
                subject + '\n',
            }
            .Where(message => message.Length > 0)
            .Distinct(StringComparer.Ordinal);
    }

    /// <summary>As <c>git stripspace</c> does it.</summary>
    private static string Clean(IEnumerable<string> lines)
    {
        var message = new StringBuilder();
        var isAfterEmpty = false;
        foreach (var line in lines.Select(line => line.TrimEnd(' ', '\t', '\r')))
        {
            if (line.Length == 0)
            {
                isAfterEmpty = message.Length > 0;
                continue;
            }

            message.Append(isAfterEmpty ? "\n" : string.Empty).Append(line).Append('\n');
            isAfterEmpty = false;
        }

        return message.ToString();
    }

    [GeneratedRegex(@"^commit(?: \((?<kind>initial|amend)\))?:(?: (?<subject>.*))?$", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex Commit();

    [GeneratedRegex("^. -+ >8 -+$", RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex Scissors();
}
