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
/// <param name="findTreeAsync">
/// Looks in the working tree for the root directory of a commit, given those of the ones before it and what tells whether it
/// is the right one; <see langword="null"/> when it is not there.
/// </param>
internal sealed partial class RecordedCommits(
    IReadOnlyList<ReflogEntry> moves,
    string lastMessage,
    IReadOnlyList<string> trees,
    Func<string, Task<string?>> readCommitAsync,
    Func<IAsyncEnumerable<string>, Func<string, bool>, Task<string?>> findTreeAsync)
{
    private const string Author = "author ";
    private const string Parent = "parent ";

    /// <summary>What was looked for; <see langword="null"/> when it was not found, or while it is looked for.</summary>
    private readonly Dictionary<string, RebuiltObject?> _found = new(StringComparer.Ordinal);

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
        if (!_found.TryGetValue(id, out var commit))
        {
            _found.Add(id, null);
            commit = await MakeAsync(id);
            _found[id] = commit;
        }

        return commit;
    }

    private async Task<RebuiltObject?> MakeAsync(string id)
    {
        foreach (var move in moves.Where(move => move.New == id).Distinct())
        {
            if (Commit().Match(move.Message) is not { Success: true } match
                || await HeadersOfAsync(move, match.Groups["kind"].Value) is not { } headers)
            {
                continue;
            }

            // A commit without changes, and one whose message was amended, has the directory of the one before.
            var before = CommitHeaders.TreesFromAsync(match.Groups["kind"].Value == "initial" ? null : move.Old, id.Length, ReadAsync);
            var messages = MessagesOf(match.Groups["subject"].Value).ToList();
            var made = trees.Append(await before.FirstOrDefaultAsync()).OfType<string>().Select(tree => WithTree(tree, headers, messages)).FirstOrDefault(commit => commit is not null);
            if (made is null && await findTreeAsync(before, tree => WithTree(tree, headers, messages) is not null) is { } found)
            {
                made = WithTree(found, headers, messages);
            }

            if (made is not null)
            {
                return made;
            }
        }

        return null;

        RebuiltObject? WithTree(string tree, string headers, List<string> messages) => messages
            .Select(message => RebuiltObject.Of("commit", Encoding.Latin1.GetBytes($"tree {tree}\n{headers}\n{message}"), id.Length, ObjectSource.Reflog))
            .FirstOrDefault(commit => commit.Id == id);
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
                var amended = await ReadAsync(move.Old);
                return amended is null
                    ? null
                    : string.Concat(amended.Split('\n').TakeWhile(line => line.Length > 0).Where(IsKept).Select(line => line + '\n')) + committer;
        }

        static bool IsKept(string line) => line.StartsWith(Parent, StringComparison.Ordinal) || line.StartsWith(Author, StringComparison.Ordinal);
    }

    /// <summary>A commit that git can read, or that can be made again itself.</summary>
    private async Task<string?> ReadAsync(string id) =>
        await readCommitAsync(id) ?? (await FindAsync(id) is { } made ? Encoding.Latin1.GetString(made.Content.Span) : null);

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
