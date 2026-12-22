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

    private const string SummaryFragment = """
        fragment summary on PullRequest {
          number title url state isDraft updatedAt reviewDecision isCrossRepository
          author { login }
          headRefName headRefOid baseRefName baseRefOid
          lastCommit: commits(last: 1) { nodes { commit { statusCheckRollup { state } } } }
        }
        """;

    private const string OpenPullRequestsQuery = """
        query($owner: String!, $name: String!) {
          repository(owner: $owner, name: $name) {
            pullRequests(states: OPEN, first: 50, orderBy: { field: UPDATED_AT, direction: DESC }) { nodes { ...summary } }
          }
        }
        """ + SummaryFragment;

    private const string BranchPullRequestsQuery = """
        query($owner: String!, $name: String!, $branch: String!) {
          repository(owner: $owner, name: $name) {
            pullRequests(headRefName: $branch, first: 10, orderBy: { field: UPDATED_AT, direction: DESC }) { nodes { ...summary } }
          }
        }
        """ + SummaryFragment;

    private const string PullRequestQuery = """
        query($owner: String!, $name: String!, $number: Int!) {
          repository(owner: $owner, name: $name) {
            pullRequest(number: $number) {
              ...summary
              latestOpinionatedReviews(first: 30) { nodes { author { login } state } }
              checkRuns: commits(last: 1) {
                nodes {
                  commit {
                    statusCheckRollup {
                      contexts(first: 50) {
                        nodes {
                          __typename
                          ... on CheckRun { name status conclusion detailsUrl checkSuite { workflowRun { url } } }
                          ... on StatusContext { context state targetUrl }
                        }
                      }
                    }
                  }
                }
              }
            }
          }
        }
        """ + SummaryFragment;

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

    /// <summary>The open pull requests, most recently updated first; at most 50.</summary>
    /// <param name="repository">The repository on github.com.</param>
    /// <param name="local">Tells whether a commit is in the local repository.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    public async Task<IReadOnlyList<PullRequestSummary>> GetOpenPullRequestsAsync(
        GitHubRepository repository, Func<string, Task<bool>> local, CancellationToken cancellationToken)
    {
        var data = await QueryAsync(repository, OpenPullRequestsQuery, Variables(repository), cancellationToken);
        return await SummariesAsync(data, local);
    }

    /// <summary>The pull request of a branch of this repository: the open one, else the one updated last.</summary>
    /// <param name="repository">The repository on github.com.</param>
    /// <param name="branch">The branch's name on github.com.</param>
    /// <param name="local">Tells whether a commit is in the local repository.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    /// <returns><see langword="null"/> when the branch has none.</returns>
    public async Task<PullRequestSummary?> FindBranchPullRequestAsync(
        GitHubRepository repository, string branch, Func<string, Task<bool>> local, CancellationToken cancellationToken)
    {
        var variables = Variables(repository);
        variables["branch"] = branch;
        var data = await QueryAsync(repository, BranchPullRequestsQuery, variables, cancellationToken);
        var own = (await SummariesAsync(data, local)).Where(pullRequest => !pullRequest.FromFork).ToList();
        return own.FirstOrDefault(pullRequest => pullRequest.State == PullRequestState.Open) ?? own.FirstOrDefault();
    }

    /// <exception cref="GitHubIssueNotFoundException">No pull request has the number.</exception>
    public async Task<PullRequestDetail> GetPullRequestAsync(
        GitHubRepository repository, int number, Func<string, Task<bool>> local, CancellationToken cancellationToken)
    {
        var variables = Variables(repository);
        variables["number"] = number;
        var data = await QueryAsync(repository, PullRequestQuery, variables, cancellationToken);
        if (!data.TryGetProperty("pullRequest", out var pullRequest) || pullRequest.ValueKind != JsonValueKind.Object)
        {
            throw new GitHubIssueNotFoundException(number);
        }

        var reviews = Nodes(pullRequest, "latestOpinionatedReviews")
            .Select(review => new PullRequestReview(Login(review), Text(review, "state") switch
            {
                "APPROVED" => ReviewState.Approved,
                "CHANGES_REQUESTED" => ReviewState.ChangesRequested,
                "DISMISSED" => ReviewState.Dismissed,
                _ => ReviewState.Commented,
            }))
            .ToList();
        var checks = Nodes(pullRequest, "checkRuns")
            .Select(node => node.TryGetProperty("commit", out var commit) ? commit : default)
            .Where(commit => commit.ValueKind == JsonValueKind.Object && commit.TryGetProperty("statusCheckRollup", out var rollup) && rollup.ValueKind == JsonValueKind.Object)
            .SelectMany(commit => Nodes(commit.GetProperty("statusCheckRollup"), "contexts"))
            .Select(ContextOf)
            .Select(context => new PullRequestCheck(context.Name, context.State, context.Url))
            .ToList();
        return new PullRequestDetail(await SummaryOfAsync(pullRequest, local), reviews, checks);
    }

    private static async Task<IReadOnlyList<PullRequestSummary>> SummariesAsync(JsonElement repository, Func<string, Task<bool>> local)
    {
        var result = new List<PullRequestSummary>();
        foreach (var node in Nodes(repository, "pullRequests"))
        {
            result.Add(await SummaryOfAsync(node, local));
        }

        return result;
    }

    private static async Task<PullRequestSummary> SummaryOfAsync(JsonElement node, Func<string, Task<bool>> local)
    {
        var headCommit = Text(node, "headRefOid") ?? string.Empty;
        var baseCommit = Text(node, "baseRefOid") ?? string.Empty;
        var rollup = Nodes(node, "lastCommit")
            .Select(last => last.TryGetProperty("commit", out var commit) && commit.TryGetProperty("statusCheckRollup", out var state) && state.ValueKind == JsonValueKind.Object
                ? Text(state, "state")
                : null)
            .FirstOrDefault();
        var number = node.GetProperty("number").GetInt32();
        return new PullRequestSummary(
            number,
            Text(node, "title") ?? string.Empty,
            Text(node, "state") switch
            {
                "OPEN" => PullRequestState.Open,
                "MERGED" => PullRequestState.Merged,
                _ => PullRequestState.Closed,
            },
            node.TryGetProperty("isDraft", out var draft) && draft.ValueKind == JsonValueKind.True,
            Login(node),
            Text(node, "headRefName") ?? string.Empty,
            headCommit,
            Text(node, "baseRefName") ?? string.Empty,
            baseCommit,
            node.TryGetProperty("isCrossRepository", out var cross) && cross.ValueKind == JsonValueKind.True,
            node.TryGetProperty("updatedAt", out var updated) && updated.TryGetDateTimeOffset(out var at) ? at : DateTimeOffset.MinValue,
            Text(node, "reviewDecision") switch
            {
                "APPROVED" => ReviewDecision.Approved,
                "CHANGES_REQUESTED" => ReviewDecision.ChangesRequested,
                "REVIEW_REQUIRED" => ReviewDecision.ReviewRequired,
                _ => null,
            },
            rollup switch
            {
                null => null,
                "SUCCESS" => CheckState.Success,
                "FAILURE" or "ERROR" => CheckState.Failure,
                _ => CheckState.Pending,
            },
            GitHubPage(Text(node, "url")) ?? throw new GitHubQueryException($"GitHub returned no page for pull request #{number}."),
            CommitId().IsMatch(headCommit) && CommitId().IsMatch(baseCommit) && await local(headCommit) && await local(baseCommit));
    }

    private static IEnumerable<JsonElement> Nodes(JsonElement element, string connection) =>
        element.TryGetProperty(connection, out var value) && value.ValueKind == JsonValueKind.Object
        && value.TryGetProperty("nodes", out var nodes) && nodes.ValueKind == JsonValueKind.Array
            ? nodes.EnumerateArray().Where(node => node.ValueKind == JsonValueKind.Object)
            : [];

    private static string? Login(JsonElement element) =>
        element.TryGetProperty("author", out var author) && author.ValueKind == JsonValueKind.Object ? Text(author, "login") : null;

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

    private static (string Name, CheckState State, Uri? Url) ContextOf(JsonElement node)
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
            return (Text(node, "name") ?? string.Empty, state, GitHubPage(run) ?? GitHubPage(Text(node, "detailsUrl")));
        }

        var status = Text(node, "state") switch
        {
            "SUCCESS" => CheckState.Success,
            "PENDING" or "EXPECTED" => CheckState.Pending,
            _ => CheckState.Failure,
        };
        return (Text(node, "context") ?? string.Empty, status, GitHubPage(Text(node, "targetUrl")));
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
