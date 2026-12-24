using System.Text.Json.Nodes;

namespace Burl.Host.Tests.GitHub;

/// <summary>Answers of the GitHub GraphQL API in the shape GitHub returns them.</summary>
internal static class GitHubAnswers
{
    public static string PullRequests(params JsonObject[] nodes) =>
        Data(new JsonObject { ["pullRequests"] = new JsonObject { ["totalCount"] = nodes.Length, ["nodes"] = new JsonArray([.. nodes]) } });

    /// <summary>The checks of the last commit of a pull request, one page of them.</summary>
    /// <param name="nodes">The checks on the page as JSON.</param>
    /// <param name="next">The cursor of the next page; <see langword="null"/> on the last one.</param>
    public static JsonObject CheckRuns(string nodes, string? next = null)
    {
        var contexts = new JsonObject
        {
            ["pageInfo"] = new JsonObject { ["hasNextPage"] = next is not null, ["endCursor"] = next },
            ["nodes"] = JsonNode.Parse($"[{nodes}]"),
        };
        var commit = new JsonObject { ["statusCheckRollup"] = new JsonObject { ["contexts"] = contexts } };
        return new JsonObject { ["nodes"] = new JsonArray(new JsonObject { ["commit"] = commit }) };
    }

    public static string Data(JsonObject repository) =>
        new JsonObject { ["data"] = new JsonObject { ["repository"] = repository } }.ToJsonString();

    public static JsonObject PullRequest(
        int number, string state, string head, string @base, string? rollup = null, string? reviewDecision = null, bool isDraft = false, bool fromFork = false) =>
        new()
        {
            ["number"] = number,
            ["title"] = $"Change {number}",
            ["url"] = $"https://github.com/example-org/app/pull/{number}",
            ["state"] = state,
            ["isDraft"] = isDraft,
            ["updatedAt"] = "2026-03-01T12:00:00Z",
            ["reviewDecision"] = reviewDecision,
            ["isCrossRepository"] = fromFork,
            ["author"] = new JsonObject { ["login"] = "bob-example" },
            ["headRefName"] = $"topic-{number}",
            ["headRefOid"] = head,
            ["baseRefName"] = "main",
            ["baseRefOid"] = @base,
            ["lastCommit"] = new JsonObject
            {
                ["nodes"] = new JsonArray(new JsonObject
                {
                    ["commit"] = new JsonObject { ["statusCheckRollup"] = rollup is null ? null : new JsonObject { ["state"] = rollup } },
                }),
            },
        };
}
