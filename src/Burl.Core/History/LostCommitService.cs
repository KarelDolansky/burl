using System.Globalization;
using System.Text;
using Burl.Core.Parsing;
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
        // --all reaches the newest stash and this worktree's HEAD only; older stashes are in the reflog of refs/stash.
        var stashes = await StashService.ListAsync(repository, cancellationToken);
        var worktrees = await WorktreeService.ListAsync(repository, cancellationToken);
        var kept = stashes.Select(stash => stash.Commit.Id).Concat(worktrees.Select(worktree => worktree.Head).OfType<string>());
        using var excluded = new MemoryStream(Encoding.ASCII.GetBytes(string.Concat(kept.Select(id => $"^{id}\n"))));
        var result = await repository.Runner.RunAsync(
            repository.Request(
                "log",
                "-z",
                "--topo-order",
                "--max-count=" + MaxCommits.ToString(CultureInfo.InvariantCulture),
                "--format=" + LogParser.Format,
                "--reflog",
                "--stdin",
                "--not",
                "--all") with
            { StandardInput = excluded },
            cancellationToken);
        return LogParser.Parse(result.StandardOutput.Span);
    }

    private static async Task<IReadOnlyList<HeadMove>> ReadHeadMovesAsync(RepositoryContext repository, CancellationToken cancellationToken)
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
