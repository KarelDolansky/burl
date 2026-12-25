namespace Burl.Core.History;

/// <summary>Which commits a history page lists. Filters combine with AND; several values of one filter with OR.</summary>
public sealed record LogQuery
{
    public const int DefaultTake = 100;

    public const int MaxTake = 1000;

    /// <summary>
    /// Where the history starts: revisions (<c>main</c>, <c>HEAD~3</c>), exclusions (<c>^main</c>) and ranges
    /// (<c>main..topic</c>, <c>main...topic</c>). <c>HEAD</c> when empty and <see cref="AllRefs"/> is off.
    /// </summary>
    public IReadOnlyList<string> Revisions { get; init; } = [];

    /// <summary>Starts from every branch, remote-tracking branch and tag and from HEAD, in addition to <see cref="Revisions"/>.</summary>
    public bool AllRefs { get; init; }

    /// <summary>Only commits that change one of these repository-relative paths (files or directories).</summary>
    public IReadOnlyList<string> Paths { get; init; } = [];

    /// <summary>What follows the name in <see cref="Authors"/> when the author has no e-mail. No e-mail can contain <c>&gt;</c>.</summary>
    internal const string NoEmail = " <>";

    /// <summary>
    /// Only commits by one of these authors (case-insensitive): e-mail addresses, or <c>name &lt;&gt;</c> for an author
    /// without one, as <see cref="Author.Id"/> has it.
    /// </summary>
    public IReadOnlyList<string> Authors { get; init; } = [];

    /// <summary>Only commits committed at or after this time.</summary>
    public DateTimeOffset? Since { get; init; }

    /// <summary>Only commits committed at or before this time.</summary>
    public DateTimeOffset? Until { get; init; }

    /// <summary>Only commits whose message, id or author matches.</summary>
    public TextFilter? Text { get; init; }

    /// <summary>Matching commits to skip from the start.</summary>
    public int Skip { get; init; }

    /// <summary>Most commits to return.</summary>
    public int Take { get; init; } = DefaultTake;

    /// <summary>Lanes the graph is drawn with, whose lines alone are returned; every lane when <see langword="null"/>.</summary>
    public int? Lanes { get; init; }

    /// <summary>Filters that leave gaps in the parent chain, so the list cannot be drawn as a graph.</summary>
    public bool HasCommitFilters => Authors.Count > 0 || Since is not null || Until is not null || Text is not null;
}

/// <summary>Text search over a commit's message, its id and its author's name and e-mail.</summary>
/// <param name="Text">The text, or a .NET regular expression when <paramref name="Regex"/> is set.</param>
/// <param name="Regex">The text is a regular expression.</param>
/// <param name="MatchCase">Letters match only in the same case.</param>
public sealed record TextFilter(string Text, bool Regex = false, bool MatchCase = false);

/// <summary>Commits of a history page, newest first.</summary>
/// <param name="Commits">The commits of the page.</param>
/// <param name="HasMore">More commits follow the page.</param>
/// <param name="SuggestCommitGraph">
/// The first page of a repository on this computer was slow and there is no commit-graph file: <c>git commit-graph
/// write</c> would help.
/// </param>
public sealed record LogPage(IReadOnlyList<CommitSummary> Commits, bool HasMore, bool SuggestCommitGraph = false)
{
    /// <summary>
    /// The graph row of each commit, continuing the previous pages; <see langword="null"/> when author, date or text
    /// filters leave gaps in the parent chain.
    /// </summary>
    public IReadOnlyList<GraphRow>? Graph { get; init; }
}
