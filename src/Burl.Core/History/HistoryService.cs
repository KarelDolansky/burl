using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using Burl.Core.Parsing;
using Burl.Core.Refs;
using Burl.Core.Repositories;

namespace Burl.Core.History;

/// <summary>Paged history from <c>git log</c>.</summary>
public static class HistoryService
{
    /// <summary>
    /// Pages read in one <c>git log</c>. Its cost is mostly fixed (the topological order of all start points), so the
    /// following pages come from the commits read ahead.
    /// </summary>
    public const int ReadAheadPages = 5;

    /// <summary>
    /// A page of the commits the query selects, newest first in topological order. Parents are rewritten past
    /// commits the paths leave out (<c>--parents</c>), so a path-limited list still forms a graph.
    /// </summary>
    /// <returns>An empty page when nothing is asked for and HEAD is unborn.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Skip is negative, take is outside 1 to <see cref="LogQuery.MaxTake"/> or lanes is below 1.</exception>
    /// <exception cref="ArgumentException">The text filter is empty or not a valid regular expression.</exception>
    /// <exception cref="RevisionNotFoundException">A revision does not name a commit.</exception>
    /// <exception cref="InvalidRepositoryPathException">A path is not allowed.</exception>
    public static async Task<LogPage> GetLogAsync(
        RepositoryContext repository,
        LogQuery query,
        HistoryOptions options,
        HistoryCache cache,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentOutOfRangeException.ThrowIfNegative(query.Skip);
        ArgumentOutOfRangeException.ThrowIfLessThan(query.Take, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.Take, LogQuery.MaxTake);
        ArgumentOutOfRangeException.ThrowIfLessThan(query.Lanes ?? 1, 1);
        var paths = query.Paths.Select(RepositoryPath.Validate).ToList();
        var matcher = query.Text is null ? null : CommitTextMatcher.Create(query.Text);
        var filters = FilterArguments(query);

        var started = Stopwatch.GetTimestamp();
        var revisions = await RevisionArguments.ResolveAsync(repository, query.Revisions, query.AllRefs, cancellationToken);
        if (revisions.Count == 0)
        {
            return new LogPage([], HasMore: false);
        }

        var page = await UnreadableRefService.SkipUnreadableAsync(
            repository,
            revisions,
            readable => matcher is null
                ? ReadGraphPageAsync(repository, query, filters, readable, paths, cache, cancellationToken)
                : SearchPageAsync(repository, Arguments(filters, readable, paths, LogParser.MessageFormat), query, matcher, cancellationToken),
            cancellationToken);

        // On a server the time is mostly the line's.
        var slow = query.Skip == 0 && !repository.IsRemote && Stopwatch.GetElapsedTime(started) > options.SlowFirstPage;
        return slow && !await HasCommitGraphAsync(repository, cancellationToken) ? page with { SuggestCommitGraph = true } : page;
    }

    /// <summary>The page at the query's position, with its graph unless filters leave out commits of it.</summary>
    private static async Task<LogPage> ReadGraphPageAsync(
        RepositoryContext repository,
        LogQuery query,
        IReadOnlyList<string> filters,
        IReadOnlyList<string> revisions,
        IReadOnlyList<string> paths,
        HistoryCache cache,
        CancellationToken cancellationToken)
    {
        LogPage page;
        var key = HistoryKeyAsync(repository, query, filters, revisions, paths, cancellationToken);
        if (query.Skip == 0)
        {
            // Only the pages after the first look into the cache, so git can answer both questions at once.
            var first = ReadPageAsync(repository, query, filters, revisions, paths, key, cache, cancellationToken);
            await Task.WhenAll(key, first);
            page = first.Result;
        }
        else
        {
            page = await ReadPageAsync(repository, query, filters, revisions, paths, key, cache, cancellationToken);
        }

        return query.HasCommitFilters
            ? page
            : page with { Graph = await LayOutAsync(repository, query, revisions, paths, page.Commits, await key, cache, cancellationToken) };
    }

    /// <summary>The <c>git log</c> options for the query's filters, without the format and paging.</summary>
    /// <exception cref="ArgumentException">An author e-mail is empty or contains a character it cannot have.</exception>
    public static IReadOnlyList<string> FilterArguments(LogQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var arguments = new List<string>();
        if (query.Authors.Count > 0)
        {
            arguments.Add("--use-mailmap");
            arguments.Add("--basic-regexp");
            arguments.Add("--regexp-ignore-case");
            arguments.AddRange(query.Authors.Select(AuthorArgument));
        }

        if (query.Since is { } since)
        {
            arguments.Add("--max-age=" + since.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        }

        if (query.Until is { } until)
        {
            arguments.Add("--min-age=" + until.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        }

        return arguments;
    }

    private static string AuthorArgument(string author)
    {
        var name = author.EndsWith(LogQuery.NoEmail, StringComparison.Ordinal) ? author[..^LogQuery.NoEmail.Length] : null;
        if (author.Length == 0 || author.Any(char.IsControl) || (name is null && author.Contains('>', StringComparison.Ordinal)))
        {
            throw new ArgumentException("An author e-mail is empty or contains '>' or a control character.", nameof(author));
        }

        return name is null ? "--author=<" + EscapeBasicRegex(author) + ">" : "--author=^" + EscapeBasicRegex(name) + " *<>$";
    }

    private static List<string> Arguments(
        IReadOnlyList<string> filters,
        IReadOnlyList<string> revisions,
        IReadOnlyList<string> paths,
        string format,
        params IEnumerable<string> paging) =>
        ["log", "-z", "--format=" + format, "--topo-order", "--parents", .. filters, .. paging, .. revisions, "--", .. paths];

    /// <summary>
    /// The page at the query's position: from the commits an earlier page read ahead when they cover it, otherwise
    /// from <c>git log</c>, reading <see cref="ReadAheadPages"/> pages. The commits after the page are kept for the
    /// next one. The first page is never read ahead, so it does not wait for its <paramref name="key"/>.
    /// </summary>
    private static async Task<LogPage> ReadPageAsync(
        RepositoryContext repository,
        LogQuery query,
        IReadOnlyList<string> filters,
        IReadOnlyList<string> revisions,
        IReadOnlyList<string> paths,
        Task<string> key,
        HistoryCache cache,
        CancellationToken cancellationToken)
    {
        var take = query.Take;
        var ahead = query.Skip == 0 ? null : cache.GetCommits(PositionKey(await key, query.Skip));
        if (ahead is null || (!ahead.ReachesEnd && ahead.Commits.Count <= take))
        {
            var count = take * ReadAheadPages + 1;
            var arguments = Arguments(
                filters,
                revisions,
                paths,
                LogParser.Format,
                "--skip=" + query.Skip.ToString(CultureInfo.InvariantCulture),
                "--max-count=" + count.ToString(CultureInfo.InvariantCulture));
            var result = await repository.Runner.RunAsync(repository.Request(arguments), cancellationToken);
            var commits = LogParser.Parse(result.StandardOutput.Span);
            ahead = new CommitsAhead(commits, ReachesEnd: commits.Count < count);
        }

        var rest = ahead.Commits.Skip(take).ToList();
        if (rest.Count > take || (ahead.ReachesEnd && rest.Count > 0))
        {
            cache.SetCommits(PositionKey(await key, query.Skip + take), ahead with { Commits = rest });
        }

        return rest.Count > 0
            ? new LogPage(ahead.Commits.Take(take).ToList(), HasMore: true)
            : new LogPage(ahead.Commits, HasMore: false);
    }

    private static string PositionKey(string key, int position) => key + position.ToString(CultureInfo.InvariantCulture);

    /// <summary>Streams the filtered history and keeps the text matches of the page; git stops once the page is full.</summary>
    private static async Task<LogPage> SearchPageAsync(
        RepositoryContext repository,
        List<string> arguments,
        LogQuery query,
        CommitTextMatcher matcher,
        CancellationToken cancellationToken)
    {
        var commits = new List<CommitSummary>(query.Take);
        var hasMore = false;
        using var pageFull = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            await repository.Runner.RunStreamingAsync(
                repository.Request(arguments),
                async (output, token) =>
                {
                    var skipped = 0;
                    await foreach (var commit in LogParser.ReadWithMessagesAsync(output, token))
                    {
                        if (!matcher.Matches(commit))
                        {
                            continue;
                        }

                        if (skipped < query.Skip)
                        {
                            skipped++;
                        }
                        else if (commits.Count < query.Take)
                        {
                            commits.Add(commit.Summary);
                        }
                        else
                        {
                            hasMore = true;
                            await pageFull.CancelAsync();
                            return;
                        }
                    }
                },
                pageFull.Token);
        }
        catch (OperationCanceledException) when (hasMore && !cancellationToken.IsCancellationRequested)
        {
        }

        return new LogPage(commits, hasMore);
    }

    /// <summary>
    /// The graph of the page, starting from the state the previous page left: from the cache, or by laying out the
    /// skipped commits again (ids and parents only) when the cache does not have it.
    /// </summary>
    private static async Task<IReadOnlyList<GraphRow>> LayOutAsync(
        RepositoryContext repository,
        LogQuery query,
        IReadOnlyList<string> revisions,
        IReadOnlyList<string> paths,
        IReadOnlyList<CommitSummary> commits,
        string key,
        HistoryCache cache,
        CancellationToken cancellationToken)
    {
        var start = GraphState.Empty;
        if (query.Skip > 0)
        {
            start = cache.GetGraph(PositionKey(key, query.Skip))
                ?? await ReplayAsync(repository, revisions, paths, query.Skip, cancellationToken);
        }

        var (rows, end) = GraphLayout.Continue(start, commits);
        cache.SetGraph(PositionKey(key, query.Skip + commits.Count), end);
        return query.Lanes is { } lanes ? [.. rows.Select(row => row.Within(lanes))] : rows;
    }

    /// <summary>
    /// Names a history by repository, filters, start points and paths. Start points are commit ids, except for all
    /// refs, which add a digest of the refs, so a moved ref names a new history.
    /// </summary>
    private static async Task<string> HistoryKeyAsync(
        RepositoryContext repository,
        LogQuery query,
        IReadOnlyList<string> filters,
        IReadOnlyList<string> revisions,
        IReadOnlyList<string> paths,
        CancellationToken cancellationToken)
    {
        var refs = string.Empty;
        if (query.AllRefs)
        {
            var result = await repository.Runner.RunAsync(
                repository.Request("for-each-ref", "--format=%(objectname)", "refs/heads", "refs/remotes", "refs/tags"),
                cancellationToken);
            refs = Convert.ToHexString(SHA256.HashData(result.StandardOutput.Span));
        }

        return string.Join('\0', [repository.GitDirectory, .. filters, string.Empty, .. revisions, refs, .. paths, string.Empty]);
    }

    private static async Task<GraphState> ReplayAsync(
        RepositoryContext repository,
        IReadOnlyList<string> revisions,
        IReadOnlyList<string> paths,
        int count,
        CancellationToken cancellationToken)
    {
        List<string> arguments =
        [
            "log", "-z", "--format=tformat:%H%x00%P", "--topo-order", "--parents",
            "--max-count=" + count.ToString(CultureInfo.InvariantCulture), .. revisions, "--", .. paths,
        ];
        var result = await repository.Runner.RunAsync(repository.Request(arguments), cancellationToken);
        return GraphLayout.Advance(GraphState.Empty, LogParser.ParseParents(result.StandardOutput.Span));
    }

    private static async Task<bool> HasCommitGraphAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        var files = repository.Files;
        var existing = await files.ExistingAsync(
            [files.Combine(repository.CommonDirectory, "objects", "info", "commit-graph"), files.Combine(repository.CommonDirectory, "objects", "info", "commit-graphs")],
            cancellationToken);
        return existing.Count > 0;
    }

    /// <summary>Escapes the characters a POSIX basic regular expression treats specially.</summary>
    private static string EscapeBasicRegex(string text) =>
        string.Concat(text.Select(c => c is '\\' or '.' or '[' or ']' or '*' or '^' or '$' ? "\\" + c : c.ToString()));
}
