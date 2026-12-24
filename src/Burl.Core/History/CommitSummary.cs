namespace Burl.Core.History;

/// <summary>One commit of a history list.</summary>
/// <param name="Id">Full commit id.</param>
/// <param name="Parents">Full ids of the parents; empty for a root commit.</param>
/// <param name="AuthorName">Author name, as <c>.mailmap</c> maps it.</param>
/// <param name="AuthorEmail">Author e-mail, as <c>.mailmap</c> maps it.</param>
/// <param name="AuthorDate">Author date with the author's offset.</param>
/// <param name="Subject">First line of the message.</param>
public sealed record CommitSummary(
    string Id,
    IReadOnlyList<string> Parents,
    string AuthorName,
    string AuthorEmail,
    DateTimeOffset AuthorDate,
    string Subject);
