namespace Burl.Core.Blame;

/// <summary>A commit that last changed lines of the annotated file.</summary>
/// <param name="Id">Full commit id.</param>
/// <param name="AuthorName">Author name.</param>
/// <param name="AuthorEmail">Author e-mail, without angle brackets.</param>
/// <param name="AuthorDate">Author date with the author's offset.</param>
/// <param name="CommitterName">Committer name.</param>
/// <param name="CommitterEmail">Committer e-mail, without angle brackets.</param>
/// <param name="CommitterDate">Committer date with the committer's offset.</param>
/// <param name="Summary">First line of the message.</param>
/// <param name="IsBoundary">The lines reach the end of the blamed history (a root commit); nothing is older.</param>
/// <param name="PreviousCommit">The parent the lines are compared with, for "annotate previous revision"; <see langword="null"/> when they were added here.</param>
/// <param name="PreviousPath">The file's path in <paramref name="PreviousCommit"/>, which differs after a rename.</param>
public sealed record BlameCommit(
    string Id,
    string AuthorName,
    string AuthorEmail,
    DateTimeOffset AuthorDate,
    string CommitterName,
    string CommitterEmail,
    DateTimeOffset CommitterDate,
    string Summary,
    bool IsBoundary,
    string? PreviousCommit,
    string? PreviousPath);

/// <summary>Consecutive lines that one commit last changed, in the order git finds them (not by line number).</summary>
/// <param name="CommitId">Full id of the commit.</param>
/// <param name="StartLine">First line in the annotated file, from 1.</param>
/// <param name="LineCount">Number of lines.</param>
/// <param name="SourceStartLine">First line in the commit's version of the file, from 1.</param>
/// <param name="SourcePath">The file's path in that commit, which differs after a rename.</param>
/// <param name="Commit">The commit's details, on the first chunk of each commit only.</param>
public sealed record BlameChunk(string CommitId, int StartLine, int LineCount, int SourceStartLine, string SourcePath, BlameCommit? Commit);
