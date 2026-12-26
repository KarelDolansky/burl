using System.Globalization;
using System.Text;
using Burl.Core.Git;
using Burl.Core.Parsing;
using Burl.Core.Refs;
using Burl.Core.Repositories;
using Burl.Core.Stashes;
using Burl.Core.Worktrees;

namespace Burl.Core.History;

/// <summary>The newest commit of a line of commits that only the reflogs still name.</summary>
/// <param name="Commit">The commit; a branch at it brings the whole line back.</param>
/// <param name="Commits">How many lost commits such a branch brings back, this one included.</param>
/// <param name="LostBy">
/// What HEAD did when it left the commit, as git recorded it (<c>reset: moving to HEAD~1</c>); <see langword="null"/>
/// when the commit was not left by HEAD.
/// </param>
/// <param name="LostAt">When HEAD left the commit.</param>
public sealed record LostCommit(CommitSummary Commit, int Commits, string? LostBy, DateTimeOffset? LostAt);

/// <summary>
/// Commits that no branch, tag, stash or worktree reaches any more, found through the reflogs: after a reset, an amended
/// commit, a rebase or a deleted branch. git deletes them once their reflog entries expire.
/// </summary>
public static class LostCommitService
{
    /// <summary>Lost commits looked at, newest first.</summary>
    public const int MaxCommits = 2000;

    /// <summary>Lines of commits returned, last lost first.</summary>
    public const int MaxLines = 200;

    private const int MaxHeadMoves = 10_000;

    /// <summary>The moves of HEAD that are looked at when git cannot read a reflog.</summary>
    private const int MaxDamagedMoves = 200;

    private const int MaxReflogBytes = 16 * 1024 * 1024;

    private static readonly IReadOnlySet<int> NamedExitCodes = new HashSet<int> { 0, 128 };

    public static async Task<IReadOnlyList<LostCommit>> ListAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var commits = await ReadLostAsync(repository, cancellationToken);
        if (commits.Count == 0)
        {
            return [];
        }

        var moves = await ReadHeadMovesAsync(repository, cancellationToken);
        var parents = commits.SelectMany(commit => commit.Parents).ToHashSet(StringComparer.Ordinal);
        var byId = commits.ToDictionary(commit => commit.Id, StringComparer.Ordinal);
        return
        [
            .. commits
                .Where(commit => !parents.Contains(commit.Id))
                .Select(commit => Describe(commit, byId, moves))
                .OrderByDescending(lost => lost.LostAt ?? lost.Commit.AuthorDate)
                .Take(MaxLines),
        ];
    }

    private static async Task<IReadOnlyList<CommitSummary>> ReadLostAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        // The refs lead to the newest stash only; older ones are in the reflog of refs/stash.
        IReadOnlyList<string> kept = [.. await ReadStashedAsync(repository, cancellationToken), .. await ReadCheckedOutAsync(repository, cancellationToken)];
        var isHeadUnreadable = await RevisionService.ResolveCommitAsync(repository, "HEAD", cancellationToken) is null
            && await UnreadableHead.FindAsync(repository, cancellationToken) is not null;
        try
        {
            // Older git reads no reflog then, and says nothing about it.
            return isHeadUnreadable && await ReadReadableMovesAsync(repository, cancellationToken) is { Count: > 0 } moves
                ? await ReadAsync([], moves)
                : await ReadAsync(["--reflog"], []);
        }
        catch (GitCommandFailedException) when (!isHeadUnreadable)
        {
            // git passes over a missing commit of a reflog, but not over a damaged one.
            var moves = await ReadReadableMovesAsync(repository, cancellationToken);
            if (moves.Count == 0)
            {
                throw;
            }

            return await ReadAsync([], moves);
        }

        Task<IReadOnlyList<CommitSummary>> ReadAsync(IReadOnlyList<string> source, IReadOnlyList<string> commits)
        {
            var revisions = Encoding.ASCII.GetBytes(string.Concat(commits.Select(id => $"{id}\n").Concat(kept.Select(id => $"^{id}\n"))));
            return UnreadableRefService.SkipUnreadableAsync(
                repository,
                [.. source, "--stdin", "--not", UnreadableRefService.EveryRef],
                async arguments =>
                {
                    using var input = new MemoryStream(revisions);
                    var result = await repository.Runner.RunAsync(
                        repository.Request(
                        [
                            "log",
                            "-z",
                            "--topo-order",
                            "--max-count=" + MaxCommits.ToString(CultureInfo.InvariantCulture),
                            "--format=" + LogParser.Format,
                            .. arguments,
                        ]) with
                        { StandardInput = input },
                        cancellationToken);
                    return LogParser.Parse(result.StandardOutput.Span);
                },
                cancellationToken);
        }
    }

    /// <summary>The commits that HEAD named last, without those that git cannot read or check out.</summary>
    private static async Task<IReadOnlyList<string>> ReadReadableMovesAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        var commits = (await ReadMovesAsync(repository, cancellationToken))
            .Take(MaxDamagedMoves)
            .Where(id => id.Any(digit => digit != '0'))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (commits.Count == 0)
        {
            return [];
        }

        // git stops at a damaged commit, so their directories are asked for once it is known which commits it can read.
        var readable = await ReadableAsync(repository, commits, cancellationToken);
        if (readable.Count == 0)
        {
            return [];
        }

        var described = await repository.Runner.RunAsync(repository.Request(["log", "--no-walk", "--format=%H %T", .. readable, "--"]), cancellationToken);
        var trees = Encoding.ASCII.GetString(described.StandardOutput.Span)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(' '))
            .ToDictionary(fields => fields[0], fields => fields[1], StringComparer.Ordinal);
        var readableTrees = await ReadableAsync(repository, [.. trees.Values.Distinct(StringComparer.Ordinal)], cancellationToken);
        return [.. readable.Where(commit => readableTrees.Contains(trees[commit]))];
    }

    /// <summary>The ids that HEAD had, last one first. Without a commit in HEAD git does not tell them, but the file of the reflog does.</summary>
    private static async Task<IEnumerable<string>> ReadMovesAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        var file = await repository.Files.ReadAsync(repository.Files.Combine(repository.GitDirectory, "logs", "HEAD"), MaxReflogBytes, cancellationToken);
        if (file.Content is { } content)
        {
            return ReflogParser.ParseFile(content);
        }

        // git prints the ids up to the first number that the reflog does not have, and reads no commit for that.
        var numbers = Enumerable.Range(0, MaxDamagedMoves).Select(number => $"HEAD@{{{number.ToString(CultureInfo.InvariantCulture)}}}");
        var named = await repository.Runner.RunAsync(
            repository.Request(["rev-parse", .. numbers]) with { SuccessExitCodes = NamedExitCodes },
            cancellationToken);
        return Encoding.ASCII.GetString(named.StandardOutput.Span)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(id => id.All(char.IsAsciiHexDigit));
    }

    private static async Task<IReadOnlyList<string>> ReadableAsync(RepositoryContext repository, List<string> objects, CancellationToken cancellationToken)
    {
        using var input = new MemoryStream(Encoding.ASCII.GetBytes(string.Concat(objects.Select(id => id + "\n"))));
        var found = await repository.Runner.RunAsync(repository.Request("cat-file", "--batch-check") with { StandardInput = input }, cancellationToken);
        return
        [
            .. Encoding.ASCII.GetString(found.StandardOutput.Span)
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Split(' '))
                .Where(fields => fields.Length == 3)
                .Select(fields => fields[0]),
        ];
    }

    /// <summary>The stashed commits; none when <c>refs/stash</c> is damaged, because nothing leads to them then.</summary>
    private static async Task<IReadOnlyList<string>> ReadStashedAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        try
        {
            return [.. (await StashService.ListAsync(repository, cancellationToken)).Select(stash => stash.Commit.Id)];
        }
        catch (GitCommandFailedException)
        {
            var refs = await UnreadableRefService.CheckAsync(repository, cancellationToken);
            if (!refs.Unreadable.Any(unreadable => unreadable.FullName == "refs/stash"))
            {
                throw;
            }

            return [];
        }
    }

    /// <summary>The commits checked out in the worktrees, without those whose object is missing.</summary>
    private static async Task<IReadOnlyList<string>> ReadCheckedOutAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        var commits = new List<string>();
        foreach (var head in (await WorktreeService.ListAsync(repository, cancellationToken)).Select(worktree => worktree.Head).OfType<string>().Distinct())
        {
            if (await repository.Objects.GetInfoAsync(head, cancellationToken) is not null)
            {
                commits.Add(head);
            }
        }

        return commits;
    }

    private static async Task<IReadOnlyList<HeadMove>> ReadHeadMovesAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        try
        {
            if (await RevisionService.ResolveCommitAsync(repository, "HEAD", cancellationToken) is null)
            {
                return [];
            }

            var result = await repository.Runner.RunAsync(
                repository.Request(
                    "log",
                    "--walk-reflogs",
                    "-z",
                    "--date=raw",
                    "--max-count=" + MaxHeadMoves.ToString(CultureInfo.InvariantCulture),
                    "--format=" + ReflogParser.Format,
                    "HEAD",
                    "--"),
                cancellationToken);
            return ReflogParser.Parse(result.StandardOutput.Span);
        }
        catch (GitCommandFailedException)
        {
            // HEAD or its reflog names a damaged commit. The lost ones can be brought back without knowing how they got lost.
            return [];
        }
    }

    private static LostCommit Describe(CommitSummary tip, Dictionary<string, CommitSummary> lost, IReadOnlyList<HeadMove> moves)
    {
        // The moves are newest first, so the one before the newest move to the commit is the one that left it.
        var arrived = 0;
        while (arrived < moves.Count && moves[arrived].Commit != tip.Id)
        {
            arrived++;
        }

        var left = arrived > 0 && arrived < moves.Count ? moves[arrived - 1] : null;
        return new LostCommit(tip, CountReached(tip, lost), left?.Message, left?.At);
    }

    private static int CountReached(CommitSummary tip, Dictionary<string, CommitSummary> lost)
    {
        var reached = new HashSet<string>(StringComparer.Ordinal) { tip.Id };
        var pending = new Stack<CommitSummary>([tip]);
        while (pending.TryPop(out var commit))
        {
            foreach (var parent in commit.Parents)
            {
                if (lost.TryGetValue(parent, out var found) && reached.Add(parent))
                {
                    pending.Push(found);
                }
            }
        }

        return reached.Count;
    }
}
