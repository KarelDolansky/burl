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
/// <param name="Url">The run to look at: the first failed one, else the first pending, else the first; the commit's checks page when Burl does not know it.</param>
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

    /// <summary>Checks of one commit read to find the run to look at; GitHub counts all of them.</summary>
    private const int MaxContexts = 30;

    /// <summary>Checks of a pull request in one answer: the most GitHub allows.</summary>
    private const int ChecksPageSize = 100;

    /// <summary>GitHub itself shows at most 1000 checks of a commit.</summary>
    private const int MaxChecksPages = 10;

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
            pullRequests(states: OPEN, first: 50, orderBy: { field: UPDATED_AT, direction: DESC }) { totalCount nodes { ...summary } }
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

    private static readonly string ChecksFragment = $$"""
        fragment checks on PullRequest {
          checkRuns: commits(last: 1) {
            nodes {
              commit {
                statusCheckRollup {
                  contexts(first: {{ChecksPageSize}}, after: $after) {
                    pageInfo { hasNextPage endCursor }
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
        """;

    private static readonly string PullRequestQuery = """
        query($owner: String!, $name: String!, $number: Int!, $after: String) {
          repository(owner: $owner, name: $name) {
            pullRequest(number: $number) {
              ...summary
              ...checks
              latestOpinionatedReviews(first: 30) { nodes { author { login } state } }
            }
          }
        }
        """ + SummaryFragment + ChecksFragment;

    private static readonly string MoreChecksQuery = """
        query($owner: String!, $name: String!, $number: Int!, $after: String) {
          repository(owner: $owner, name: $name) {
            pullRequest(number: $number) { ...checks }
          }
        }
        """ + ChecksFragment;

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
                  checkRunCountsByState { state count }
                  statusContextCountsByState { state count }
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

    /// <summary>The open pull requests, most recently updated first, at most 50, and how many are open.</summary>
    /// <param name="repository">The repository on github.com.</param>
    /// <param name="local">Tells whether a commit is in the local repository.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    public async Task<PullRequestList> GetOpenPullRequestsAsync(
        GitHubRepository repository, Func<string, Task<bool>> local, CancellationToken cancellationToken)
    {
        var data = await QueryAsync(repository, OpenPullRequestsQuery, Variables(repository), cancellationToken);
        var pullRequests = await SummariesAsync(data, local);
        return new PullRequestList(pullRequests, data.GetProperty("pullRequests").GetProperty("totalCount").GetInt32());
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

    /// <summary>A pull request with its checks: the failed ones first, then those that have not finished.</summary>
    /// <param name="repository">The repository on github.com.</param>
    /// <param name="number">The pull request's number.</param>
    /// <param name="local">Tells whether a commit is in the local repository.</param>
    /// <param name="cancellationToken">Request aborted.</param>
    /// <exception cref="GitHubIssueNotFoundException">No pull request has the number.</exception>
    public async Task<PullRequestDetail> GetPullRequestAsync(
        GitHubRepository repository, int number, Func<string, Task<bool>> local, CancellationToken cancellationToken)
    {
        var variables = Variables(repository);
        variables["number"] = number;
        var pullRequest = await QueryPullRequestAsync(repository, number, PullRequestQuery, variables, cancellationToken);

        var reviews = Nodes(pullRequest, "latestOpinionatedReviews")
            .Select(review => new PullRequestReview(Login(review), Text(review, "state") switch
            {
                "APPROVED" => ReviewState.Approved,
                "CHANGES_REQUESTED" => ReviewState.ChangesRequested,
                "DISMISSED" => ReviewState.Dismissed,
                _ => ReviewState.Commented,
            }))
            .ToList();
        var checks = await ChecksAsync(repository, number, pullRequest, variables, cancellationToken);
        return new PullRequestDetail(await SummaryOfAsync(pullRequest, local), reviews, checks);
    }

    private async Task<JsonElement> QueryPullRequestAsync(
        GitHubRepository repository, int number, string query, Dictionary<string, object> variables, CancellationToken cancellationToken)
    {
        var data = await QueryAsync(repository, query, variables, cancellationToken);
        return data.TryGetProperty("pullRequest", out var pullRequest) && pullRequest.ValueKind == JsonValueKind.Object
            ? pullRequest
            : throw new GitHubIssueNotFoundException(number);
    }

    /// <summary>The checks in the answer and on the pages after it.</summary>
    private async Task<IReadOnlyList<PullRequestCheck>> ChecksAsync(
        GitHubRepository repository, int number, JsonElement pullRequest, Dictionary<string, object> variables, CancellationToken cancellationToken)
    {
        var checks = new List<PullRequestCheck>();
        for (var page = 1; ; page++)
        {
            var rollup = Nodes(pullRequest, "checkRuns").Select(RollupOf).FirstOrDefault();
            if (rollup.ValueKind != JsonValueKind.Object)
            {
                break;
            }

            checks.AddRange(Nodes(rollup, "contexts").Select(ContextOf).Select(context => new PullRequestCheck(context.Name, context.State, context.Url)));
            if (page == MaxChecksPages || NextPage(rollup.GetProperty("contexts")) is not { } next)
            {
                break;
            }

            variables["after"] = next;
            pullRequest = await QueryPullRequestAsync(repository, number, MoreChecksQuery, variables, cancellationToken);
        }

        return [.. checks.OrderBy(check => check.State switch { CheckState.Failure => 0, CheckState.Pending => 1, _ => 2 })];
    }

    /// <returns>The cursor of the page after this one; <see langword="null"/> on the last page.</returns>
    private static string? NextPage(JsonElement connection) =>
        connection.TryGetProperty("pageInfo", out var page) && page.GetProperty("hasNextPage").GetBoolean() ? Text(page, "endCursor") : null;

    /// <summary>The <c>statusCheckRollup</c> of a pull request's commit; undefined or null without checks.</summary>
    private static JsonElement RollupOf(JsonElement node) =>
        node.TryGetProperty("commit", out var commit) && commit.ValueKind == JsonValueKind.Object && commit.TryGetProperty("statusCheckRollup", out var rollup)
            ? rollup
            : default;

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
        var rollup = Nodes(node, "lastCommit").Select(RollupOf).FirstOrDefault();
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
            rollup.ValueKind == JsonValueKind.Object ? StateOf(rollup) : null,
            GitHubPage(Text(node, "url")) ?? throw new GitHubQueryException($"GitHub returned no page for pull request #{number}."),
            CommitId().IsMatch(headCommit) && CommitId().IsMatch(baseCommit) && await local(headCommit) && await local(baseCommit));
    }

    private static IEnumerable<JsonElement> Nodes(JsonElement element, string connection) =>
        element.TryGetProperty(connection, out var value) && value.ValueKind == JsonValueKind.Object ? Nodes(value) : [];

    private static IEnumerable<JsonElement> Nodes(JsonElement connection) =>
        connection.TryGetProperty("nodes", out var nodes) && nodes.ValueKind == JsonValueKind.Array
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
        var contexts = rollup.GetProperty("contexts");
        var counts = Counts(contexts, "checkRunCountsByState", CheckRunState)
            .Concat(Counts(contexts, "statusContextCountsByState", StatusState))
            .ToLookup(count => count.State, count => count.Count);
        var (passed, failed, pending) = (counts[CheckState.Success].Sum(), counts[CheckState.Failure].Sum(), counts[CheckState.Pending].Sum());
        var toLookAt = failed > 0 ? CheckState.Failure : pending > 0 ? CheckState.Pending : CheckState.Success;
        var url = Nodes(contexts)
            .Select(ContextOf)
            .Where(context => context.State == toLookAt)
            .Select(context => context.Url)
            .FirstOrDefault(page => page is not null)
            ?? new Uri($"{repository.WebUrl.AbsoluteUri}/commit/{commit}/checks");
        return new CommitChecks(commit, StateOf(rollup), passed, failed, pending, url);
    }

    private static CheckState StateOf(JsonElement rollup) => Text(rollup, "state") switch
    {
        "SUCCESS" => CheckState.Success,
        "FAILURE" or "ERROR" => CheckState.Failure,
        _ => CheckState.Pending,
    };

    private static IEnumerable<(CheckState State, int Count)> Counts(JsonElement contexts, string name, Func<string?, CheckState> stateOf) =>
        contexts.TryGetProperty(name, out var counts) && counts.ValueKind == JsonValueKind.Array
            ? counts.EnumerateArray().Select(count => (stateOf(Text(count, "state")), count.GetProperty("count").GetInt32()))
            : [];

    /// <param name="state">The conclusion of a finished check run, else its status.</param>
    private static CheckState CheckRunState(string? state) => state switch
    {
        "SUCCESS" or "NEUTRAL" or "SKIPPED" => CheckState.Success,
        "QUEUED" or "IN_PROGRESS" or "PENDING" or "WAITING" or "REQUESTED" => CheckState.Pending,
        _ => CheckState.Failure,
    };

    private static CheckState StatusState(string? state) => state switch
    {
        "SUCCESS" => CheckState.Success,
        "PENDING" or "EXPECTED" => CheckState.Pending,
        _ => CheckState.Failure,
    };

    private static (string Name, CheckState State, Uri? Url) ContextOf(JsonElement node)
    {
        if (node.GetProperty("__typename").GetString() == "CheckRun")
        {
            var state = Text(node, "status") == "COMPLETED" ? CheckRunState(Text(node, "conclusion")) : CheckState.Pending;
            var run = node.TryGetProperty("checkSuite", out var suite) && suite.ValueKind == JsonValueKind.Object
                && suite.TryGetProperty("workflowRun", out var workflowRun) && workflowRun.ValueKind == JsonValueKind.Object
                    ? Text(workflowRun, "url")
                    : null;
            return (Text(node, "name") ?? string.Empty, state, GitHubPage(run) ?? GitHubPage(Text(node, "detailsUrl")));
        }

        return (Text(node, "context") ?? string.Empty, StatusState(Text(node, "state")), GitHubPage(Text(node, "targetUrl")));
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
