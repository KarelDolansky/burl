using System.Globalization;
using Burl.Core.Parsing;
using Burl.Core.Repositories;

namespace Burl.Core.History;

/// <summary>Paged history from <c>git log</c>.</summary>
public static class HistoryService
{
    /// <summary>A page of commits reachable from the query's revision, newest first in topological order.</summary>
    /// <returns>An empty page when HEAD is unborn and no revision is given.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Skip is negative or take is outside 1 to <see cref="LogQuery.MaxTake"/>.</exception>
    /// <exception cref="RevisionNotFoundException">The revision does not name a commit.</exception>
    /// <exception cref="InvalidRepositoryPathException">The path is not allowed.</exception>
    public static async Task<LogPage> GetLogAsync(RepositoryContext repository, LogQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfNegative(query.Skip);
        ArgumentOutOfRangeException.ThrowIfLessThan(query.Take, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.Take, LogQuery.MaxTake);
        var path = query.Path is null ? null : RepositoryPath.Validate(query.Path);

        var commit = await RevisionService.ResolveCommitAsync(repository, query.Revision ?? "HEAD", cancellationToken);
        if (commit is null)
        {
            return query.Revision is null
                ? new LogPage([], HasMore: false)
                : throw new RevisionNotFoundException($"'{query.Revision}' does not name a commit.");
        }

        List<string> arguments =
        [
            "log", "-z", "--format=" + LogParser.Format, "--topo-order",
            "--skip=" + query.Skip.ToString(CultureInfo.InvariantCulture),
            "--max-count=" + (query.Take + 1).ToString(CultureInfo.InvariantCulture),
            commit, "--",
        ];
        if (path is not null)
        {
            arguments.Add(path);
        }

        var result = await repository.Runner.RunAsync(repository.Request(arguments), cancellationToken);
        var commits = LogParser.Parse(result.StandardOutput.Span);
        return commits.Count > query.Take
            ? new LogPage(commits.Take(query.Take).ToList(), HasMore: true)
            : new LogPage(commits, HasMore: false);
    }
}
