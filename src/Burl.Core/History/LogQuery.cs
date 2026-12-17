namespace Burl.Core.History;

/// <summary>A page of history.</summary>
/// <param name="Revision">Where the history starts; <c>HEAD</c> when <see langword="null"/>.</param>
/// <param name="Path">Only commits that change this repository-relative path.</param>
/// <param name="Skip">Commits to skip from the start.</param>
/// <param name="Take">Most commits to return.</param>
public sealed record LogQuery(string? Revision = null, string? Path = null, int Skip = 0, int Take = LogQuery.DefaultTake)
{
    public const int DefaultTake = 100;

    public const int MaxTake = 1000;
}

/// <summary>Commits of a history page, newest first.</summary>
/// <param name="Commits">The commits of the page.</param>
/// <param name="HasMore">More commits follow the page.</param>
public sealed record LogPage(IReadOnlyList<CommitSummary> Commits, bool HasMore);
