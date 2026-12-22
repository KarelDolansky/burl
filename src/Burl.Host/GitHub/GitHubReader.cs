using System.Text.Json;
using System.Text.RegularExpressions;
using Burl.Core.GitHub;

namespace Burl.Host.GitHub;

/// <summary>Burl has no token for github.com.</summary>
public sealed class GitHubNotSignedInException() : Exception("Burl is not signed in to GitHub.");

/// <summary>The repository does not exist on github.com, or the signed-in user cannot see it.</summary>
public sealed class GitHubRepositoryNotAccessibleException(GitHubRepository repository)
    : Exception($"{repository.Owner}/{repository.Name} does not exist on GitHub or the signed-in account cannot see it.");

/// <summary>No issue or pull request has the number.</summary>
public sealed class GitHubIssueNotFoundException(int number) : Exception($"#{number} does not exist.");

public enum CheckState
{
    Success,
    Failure,
    Pending,
}

/// <summary>The checks (GitHub Actions runs and commit statuses) of one commit.</summary>
/// <param name="Commit">Full commit id.</param>
/// <param name="State">The combined state.</param>
/// <param name="Passed">Checks that passed, were skipped or neutral.</param>
/// <param name="Failed">Checks that failed, timed out or were cancelled.</param>
/// <param name="Pending">Checks that have not finished.</param>
/// <param name="Url">The run to look at: the first failed one, else the first pending, else the first; the commit's checks page when none is on github.com.</param>
public sealed record CommitChecks(string Commit, CheckState State, int Passed, int Failed, int Pending, Uri Url);

public enum GitHubIssueState
{
    Open,
    Closed,
    Merged,
}

/// <summary>An issue or pull request.</summary>
public sealed record GitHubIssue(int Number, string Title, GitHubIssueState State, bool IsPullRequest, bool IsDraft, Uri Url);

/// <summary>Reads a repository on github.com through the GraphQL API with the account's token.</summary>
internal sealed partial class GitHubReader(GitHubGraphQlClient graphQl, GitHubAccount account)
{
    /// <summary>Commits one request asks about.</summary>
    public const int MaxCommits = 50;

    /// <summary>Checks counted for one commit.</summary>
    private const int MaxContexts = 30;

    private const string IssueQuery = """
        query($owner: String!, $name: String!, $number: Int!) {
          repository(owner: $owner, name: $name) {
            issueOrPullRequest(number: $number) {
              __typename
              ... on Issue { title state url }
              ... on PullRequest { title state isDraft url }
            }
          }
        }
        """;

    /// <returns>The checks of the commits that have any; others are left out.</returns>
    /// <exception cref="ArgumentException">More than <see cref="MaxCommits"/> commits, or one is not a full SHA-1 id.</exception>
    public async Task<IReadOnlyList<CommitChecks>> GetChecksAsync(GitHubRepository repository, IReadOnlyList<string> commits, CancellationToken cancellationToken)
    {
        if (commits.Count > MaxCommits)
        {
            throw new ArgumentException($"At most {MaxCommits} commits are checked at once.", nameof(commits));
        }

        if (commits.FirstOrDefault(commit => !CommitId().IsMatch(commit)) is { } invalid)
        {
            throw new ArgumentException($"'{invalid}' is not a full commit id.", nameof(commits));
        }

        if (commits.Count == 0)
        {
            return [];
        }

        var variables = Variables(repository);
        var declarations = new List<string> { "$owner: String!", "$name: String!" };
        var fields = new List<string>();
        for (var index = 0; index < commits.Count; index++)
        {
            variables[$"c{index}"] = commits[index];
            declarations.Add($"$c{index}: GitObjectID!");
            fields.Add($"c{index}: object(oid: $c{index}) {{ ...checks }}");
        }

        var query = $$"""
            query({{string.Join(", ", declarations)}}) {
              repository(owner: $owner, name: $name) {
                {{string.Join("\n    ", fields)}}
              }
            }
            fragment checks on Commit {
              statusCheckRollup {
                state
                contexts(first: {{MaxContexts}}) {
                  nodes {
                    __typename
                    ... on CheckRun { status conclusion detailsUrl checkSuite { workflowRun { url } } }
                    ... on StatusContext { state targetUrl }
                  }
                }
              }
            }
            """;
        var data = await QueryAsync(repository, query, variables, cancellationToken);
        var result = new List<CommitChecks>();
        for (var index = 0; index < commits.Count; index++)
        {
            if (data.TryGetProperty($"c{index}", out var commit) && commit.ValueKind == JsonValueKind.Object
                && commit.TryGetProperty("statusCheckRollup", out var rollup) && rollup.ValueKind == JsonValueKind.Object)
            {
                result.Add(ChecksOf(repository, commits[index], rollup));
            }
        }

        return result;
    }

    /// <exception cref="GitHubIssueNotFoundException">No issue or pull request has the number.</exception>
    public async Task<GitHubIssue> GetIssueAsync(GitHubRepository repository, int number, CancellationToken cancellationToken)
    {
        var variables = Variables(repository);
        variables["number"] = number;
        var data = await QueryAsync(repository, IssueQuery, variables, cancellationToken);
        if (!data.TryGetProperty("issueOrPullRequest", out var issue) || issue.ValueKind != JsonValueKind.Object)
        {
            throw new GitHubIssueNotFoundException(number);
        }

        var isPullRequest = issue.GetProperty("__typename").GetString() == "PullRequest";
        var state = issue.GetProperty("state").GetString() switch
        {
            "OPEN" => GitHubIssueState.Open,
            "MERGED" => GitHubIssueState.Merged,
            _ => GitHubIssueState.Closed,
        };
        return new GitHubIssue(
            number,
            issue.GetProperty("title").GetString() ?? string.Empty,
            state,
            isPullRequest,
            isPullRequest && issue.TryGetProperty("isDraft", out var draft) && draft.ValueKind == JsonValueKind.True,
            GitHubPage(issue.GetProperty("url").GetString()) ?? new Uri($"{repository.WebUrl.AbsoluteUri}/issues/{number}"));
    }

    /// <returns>The <c>repository</c> object of the answer.</returns>
    private async Task<JsonElement> QueryAsync(GitHubRepository repository, string query, Dictionary<string, object> variables, CancellationToken cancellationToken)
    {
        var token = await account.GetTokenAsync(cancellationToken) ?? throw new GitHubNotSignedInException();
        JsonElement data;
        try
        {
            data = await graphQl.QueryAsync(token, query, variables, cancellationToken);
        }
        catch (GitHubUnauthorizedException)
        {
            await account.ReportRefusedAsync(token, cancellationToken);
            throw new GitHubNotSignedInException();
        }

        return data.TryGetProperty("repository", out var found) && found.ValueKind == JsonValueKind.Object
            ? found
            : throw new GitHubRepositoryNotAccessibleException(repository);
    }

    private static Dictionary<string, object> Variables(GitHubRepository repository) =>
        new() { ["owner"] = repository.Owner, ["name"] = repository.Name };

    private static CommitChecks ChecksOf(GitHubRepository repository, string commit, JsonElement rollup)
    {
        var state = rollup.GetProperty("state").GetString() switch
        {
            "SUCCESS" => CheckState.Success,
            "FAILURE" or "ERROR" => CheckState.Failure,
            _ => CheckState.Pending,
        };
        var contexts = rollup.TryGetProperty("contexts", out var list) && list.TryGetProperty("nodes", out var nodes) && nodes.ValueKind == JsonValueKind.Array
            ? nodes.EnumerateArray().Where(node => node.ValueKind == JsonValueKind.Object).Select(ContextOf).ToList()
            : [];
        var url = contexts.Where(context => context.State == CheckState.Failure)
            .Concat(contexts.Where(context => context.State == CheckState.Pending))
            .Concat(contexts)
            .Select(context => context.Url)
            .FirstOrDefault(page => page is not null)
            ?? new Uri($"{repository.WebUrl.AbsoluteUri}/commit/{commit}/checks");
        return new CommitChecks(
            commit,
            state,
            contexts.Count(context => context.State == CheckState.Success),
            contexts.Count(context => context.State == CheckState.Failure),
            contexts.Count(context => context.State == CheckState.Pending),
            url);
    }

    private static (CheckState State, Uri? Url) ContextOf(JsonElement node)
    {
        if (node.GetProperty("__typename").GetString() == "CheckRun")
        {
            var state = Text(node, "status") != "COMPLETED"
                ? CheckState.Pending
                : Text(node, "conclusion") switch
                {
                    "SUCCESS" or "NEUTRAL" or "SKIPPED" => CheckState.Success,
                    _ => CheckState.Failure,
                };
            var run = node.TryGetProperty("checkSuite", out var suite) && suite.ValueKind == JsonValueKind.Object
                && suite.TryGetProperty("workflowRun", out var workflowRun) && workflowRun.ValueKind == JsonValueKind.Object
                    ? Text(workflowRun, "url")
                    : null;
            return (state, GitHubPage(run) ?? GitHubPage(Text(node, "detailsUrl")));
        }

        var status = Text(node, "state") switch
        {
            "SUCCESS" => CheckState.Success,
            "PENDING" or "EXPECTED" => CheckState.Pending,
            _ => CheckState.Failure,
        };
        return (status, GitHubPage(Text(node, "targetUrl")));
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Only pages Burl may open: https on github.com.</summary>
    private static Uri? GitHubPage(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var page) && page.Scheme == Uri.UriSchemeHttps && page.IsDefaultPort
        && string.Equals(page.Host, GitHubRepository.Host, StringComparison.OrdinalIgnoreCase) && page.UserInfo.Length == 0
            ? page
            : null;

    [GeneratedRegex("^[0-9a-f]{40}$")]
    private static partial Regex CommitId();
}
