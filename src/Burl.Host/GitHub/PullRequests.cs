namespace Burl.Host.GitHub;

public enum PullRequestState
{
    Open,
    Closed,
    Merged,
}

/// <summary>What the reviews decided, as GitHub's branch protection counts them.</summary>
public enum ReviewDecision
{
    Approved,
    ChangesRequested,
    ReviewRequired,
}

public enum ReviewState
{
    Approved,
    ChangesRequested,
    Commented,
    Dismissed,
}

/// <summary>A pull request as lists show it.</summary>
/// <param name="Number">Its number.</param>
/// <param name="Title">Its title.</param>
/// <param name="State">Open, closed or merged.</param>
/// <param name="IsDraft">Still a draft.</param>
/// <param name="Author">Login of the author; null for a deleted account.</param>
/// <param name="HeadBranch">The branch with the changes.</param>
/// <param name="HeadCommit">The last commit of the changes.</param>
/// <param name="BaseBranch">The branch the changes go into.</param>
/// <param name="BaseCommit">The commit of the base branch GitHub compares with.</param>
/// <param name="FromFork">The changes come from another repository.</param>
/// <param name="UpdatedAt">Last activity.</param>
/// <param name="ReviewDecision">What the reviews decided; null when the repository requires none.</param>
/// <param name="Checks">The combined state of the checks of the last commit; null without checks.</param>
/// <param name="Url">Its page.</param>
/// <param name="Comparable">Both commits are in the local repository, so the Compare view can show the changes.</param>
public sealed record PullRequestSummary(
    int Number,
    string Title,
    PullRequestState State,
    bool IsDraft,
    string? Author,
    string HeadBranch,
    string HeadCommit,
    string BaseBranch,
    string BaseCommit,
    bool FromFork,
    DateTimeOffset UpdatedAt,
    ReviewDecision? ReviewDecision,
    CheckState? Checks,
    Uri Url,
    bool Comparable);

/// <summary>Open pull requests, most recently updated first.</summary>
/// <param name="PullRequests">At most 50 of them.</param>
/// <param name="Total">How many are open.</param>
public sealed record PullRequestList(IReadOnlyList<PullRequestSummary> PullRequests, int Total);

/// <summary>The latest review of one reviewer that approved or asked for changes, or a comment.</summary>
public sealed record PullRequestReview(string? Author, ReviewState State);

/// <summary>One check of the last commit.</summary>
/// <param name="Name">The check run or status context.</param>
/// <param name="State">Its state.</param>
/// <param name="Url">Its page on github.com; null when it is elsewhere.</param>
public sealed record PullRequestCheck(string Name, CheckState State, Uri? Url);

/// <summary>A pull request with its reviews and checks.</summary>
public sealed record PullRequestDetail(PullRequestSummary PullRequest, IReadOnlyList<PullRequestReview> Reviews, IReadOnlyList<PullRequestCheck> Checks);
