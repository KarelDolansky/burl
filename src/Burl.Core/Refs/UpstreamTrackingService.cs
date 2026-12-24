using System.Collections.Concurrent;
using System.Text;
using Burl.Core.Parsing;
using Burl.Core.Repositories;

namespace Burl.Core.Refs;

/// <summary>
/// Ahead/behind of chosen local branches against their upstreams (4.10: only for the branches the UI shows). A branch
/// at the commit of its upstream needs no counting. The others that share an upstream are counted in one
/// <c>for-each-ref %(ahead-behind:…)</c> call (git 2.41), which walks the history once for all of them; older git counts
/// each branch with <c>rev-list --left-right --count</c>. At most <see cref="MaxParallelCounts"/> upstreams are counted
/// at a time.
/// </summary>
public static class UpstreamTrackingService
{
    /// <summary>Branches one request may ask for.</summary>
    public const int MaxBranches = 200;

    private const int MaxParallelCounts = 4;

    private const string BranchPrefix = "refs/heads/";

    /// <summary>The tracking state of each of <paramref name="branches"/> (full names) that has an upstream.</summary>
    /// <exception cref="ArgumentException">A name is not a full local branch name, or there are too many.</exception>
    public static async Task<IReadOnlyList<UpstreamTracking>> GetAsync(
        RepositoryContext repository,
        IReadOnlyList<string> branches,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(branches);
        if (branches.Count > MaxBranches)
        {
            throw new ArgumentException($"At most {MaxBranches} branches can be asked for at once.", nameof(branches));
        }

        if (branches.FirstOrDefault(name => !name.StartsWith(BranchPrefix, StringComparison.Ordinal) || name.Length == BranchPrefix.Length) is { } invalid)
        {
            throw new ArgumentException($"'{invalid}' is not the full name of a local branch (refs/heads/…).", nameof(branches));
        }

        var wanted = branches.ToHashSet(StringComparer.Ordinal);
        if (wanted.Count == 0)
        {
            return [];
        }

        // A for-each-ref pattern also matches the refs below it (refs/heads/a matches refs/heads/a/b), so the output is
        // filtered to the names asked for.
        var upstreams = (await ForEachRefAsync(repository, "%(refname)%00%(objectname)%00%(upstream)%00%(upstream:short)", 4, wanted, cancellationToken))
            .Where(fields => wanted.Contains(fields[0]) && fields[2].Length > 0)
            .Select(fields => (Branch: fields[0], Commit: fields[1], UpstreamRef: fields[2], Upstream: fields[3]))
            .ToList();
        var targets = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var upstream in upstreams.Select(u => u.UpstreamRef).Distinct(StringComparer.Ordinal))
        {
            if (await RevisionService.ResolveCommitAsync(repository, upstream, cancellationToken) is { } commit)
            {
                targets[upstream] = commit;
            }
        }

        var counts = new ConcurrentDictionary<string, (int Ahead, int Behind)>(StringComparer.Ordinal);
        foreach (var same in upstreams.Where(u => targets.GetValueOrDefault(u.UpstreamRef) == u.Commit))
        {
            counts[same.Branch] = (0, 0);
        }

        await Parallel.ForEachAsync(
            upstreams
                .Where(u => targets.ContainsKey(u.UpstreamRef) && !counts.ContainsKey(u.Branch))
                .GroupBy(u => u.UpstreamRef, u => u.Branch, StringComparer.Ordinal),
            new ParallelOptions { MaxDegreeOfParallelism = MaxParallelCounts, CancellationToken = cancellationToken },
            async (group, token) =>
            {
                foreach (var (branch, count) in await CountAsync(repository, targets[group.Key], [.. group], token))
                {
                    counts[branch] = count;
                }
            });

        return
        [
            .. upstreams.Select(u => counts.TryGetValue(u.Branch, out var count)
                ? new UpstreamTracking(u.Branch, u.Upstream, Gone: false, count.Ahead, count.Behind)
                : new UpstreamTracking(u.Branch, u.Upstream, Gone: true, Ahead: 0, Behind: 0)),
        ];
    }

    private static async Task<IEnumerable<KeyValuePair<string, (int Ahead, int Behind)>>> CountAsync(
        RepositoryContext repository,
        string upstreamCommit,
        IReadOnlyList<string> branches,
        CancellationToken cancellationToken)
    {
        if (repository.Capabilities.AheadBehindFormat)
        {
            var result = await repository.Runner.RunAsync(
                repository.Request(["for-each-ref", $"--format=%(refname)%00%(ahead-behind:{upstreamCommit})", .. branches]),
                cancellationToken);
            return AheadBehindParser.ParseRefs(result.StandardOutput.Span).Where(pair => branches.Contains(pair.Key, StringComparer.Ordinal));
        }

        var counts = new List<KeyValuePair<string, (int, int)>>(branches.Count);
        foreach (var branch in branches)
        {
            var result = await repository.Runner.RunAsync(
                repository.Request("rev-list", "--left-right", "--count", $"{branch}...{upstreamCommit}", "--"),
                cancellationToken);
            counts.Add(new(branch, AheadBehindParser.ParseRevList(result.StandardOutput.Span)));
        }

        return counts;
    }

    /// <exception cref="GitOutputException">A line does not have <paramref name="fieldCount"/> fields.</exception>
    private static async Task<List<string[]>> ForEachRefAsync(
        RepositoryContext repository,
        string format,
        int fieldCount,
        IEnumerable<string> patterns,
        CancellationToken cancellationToken)
    {
        var result = await repository.Runner.RunAsync(
            repository.Request(["for-each-ref", "--format=" + format, .. patterns]),
            cancellationToken);
        var lines = Encoding.UTF8.GetString(result.StandardOutput.Span).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split('\0')).ToList();
        if (lines.Find(fields => fields.Length != fieldCount) is { } line)
        {
            throw new GitOutputException($"git for-each-ref printed a line with {line.Length} fields instead of {fieldCount}.");
        }

        return lines;
    }
}
