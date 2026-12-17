using System.Diagnostics;
using System.Globalization;
using Burl.Core.Parsing;
using Burl.Core.Repositories;

namespace Burl.Core.History;

/// <summary>Paged history from <c>git log</c>.</summary>
public static class HistoryService
{
    /// <summary>
    /// A page of the commits the query selects, newest first in topological order. Parents are rewritten past
    /// commits the paths leave out (<c>--parents</c>), so a path-limited list still forms a graph.
    /// </summary>
    /// <returns>An empty page when nothing is asked for and HEAD is unborn.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Skip is negative or take is outside 1 to <see cref="LogQuery.MaxTake"/>.</exception>
    /// <exception cref="ArgumentException">The text filter is empty or not a valid regular expression.</exception>
    /// <exception cref="RevisionNotFoundException">A revision does not name a commit.</exception>
    /// <exception cref="InvalidRepositoryPathException">A path is not allowed.</exception>
    public static async Task<LogPage> GetLogAsync(
        RepositoryContext repository,
        LogQuery query,
        HistoryOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegative(query.Skip);
        ArgumentOutOfRangeException.ThrowIfLessThan(query.Take, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.Take, LogQuery.MaxTake);
        var paths = query.Paths.Select(RepositoryPath.Validate).ToList();
        var matcher = query.Text is null ? null : CommitTextMatcher.Create(query.Text);
        var filters = FilterArguments(query);

        var started = Stopwatch.GetTimestamp();
        var revisions = await RevisionArguments.ResolveAsync(repository, query.Revisions, query.AllRefs, cancellationToken);
        if (revisions.Count == 0)
        {
            return new LogPage([], HasMore: false);
        }

        var page = matcher is null
            ? await ReadPageAsync(repository, Arguments(query, filters, revisions, paths, LogParser.Format, paged: true), query.Take, cancellationToken)
            : await SearchPageAsync(repository, Arguments(query, filters, revisions, paths, LogParser.MessageFormat, paged: false), query, matcher, cancellationToken);

        var slow = query.Skip == 0 && Stopwatch.GetElapsedTime(started) > options.SlowFirstPage;
        return slow && !HasCommitGraph(repository) ? page with { SuggestCommitGraph = true } : page;
    }

    /// <summary>The <c>git log</c> options for the query's filters, without the format and paging.</summary>
    /// <exception cref="ArgumentException">An author e-mail is empty or contains a character it cannot have.</exception>
    public static IReadOnlyList<string> FilterArguments(LogQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var arguments = new List<string>();
        if (query.Authors.Count > 0)
        {
            if (query.Authors.Any(email => email.Length == 0 || email.Any(c => char.IsControl(c) || c is '<' or '>')))
            {
                throw new ArgumentException("An author e-mail is empty or contains '<', '>' or a control character.", nameof(query));
            }

            arguments.Add("--basic-regexp");
            arguments.Add("--regexp-ignore-case");
            arguments.AddRange(query.Authors.Select(email => "--author=<" + EscapeBasicRegex(email) + ">"));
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

    private static List<string> Arguments(
        LogQuery query,
        IReadOnlyList<string> filters,
        IReadOnlyList<string> revisions,
        IReadOnlyList<string> paths,
        string format,
        bool paged)
    {
        List<string> arguments = ["log", "-z", "--format=" + format, "--topo-order", "--parents", .. filters];
        if (paged)
        {
            arguments.Add("--skip=" + query.Skip.ToString(CultureInfo.InvariantCulture));
            arguments.Add("--max-count=" + (query.Take + 1).ToString(CultureInfo.InvariantCulture));
        }

        arguments.AddRange(revisions);
        arguments.Add("--");
        arguments.AddRange(paths);
        return arguments;
    }

    private static async Task<LogPage> ReadPageAsync(RepositoryContext repository, List<string> arguments, int take, CancellationToken cancellationToken)
    {
        var result = await repository.Runner.RunAsync(repository.Request(arguments), cancellationToken);
        var commits = LogParser.Parse(result.StandardOutput.Span);
        return commits.Count > take
            ? new LogPage(commits.Take(take).ToList(), HasMore: true)
            : new LogPage(commits, HasMore: false);
    }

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

    private static bool HasCommitGraph(RepositoryContext repository)
    {
        var info = Path.Combine(repository.CommonDirectory, "objects", "info");
        return File.Exists(Path.Combine(info, "commit-graph")) || Directory.Exists(Path.Combine(info, "commit-graphs"));
    }

    /// <summary>Escapes the characters a POSIX basic regular expression treats specially.</summary>
    private static string EscapeBasicRegex(string text) =>
        string.Concat(text.Select(c => c is '\\' or '.' or '[' or ']' or '*' or '^' or '$' ? "\\" + c : c.ToString()));
}
