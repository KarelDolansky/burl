using Burl.Core.Diff;

namespace Burl.Core.History;

/// <summary>A commit that changed a file, with the file's path in that commit.</summary>
/// <param name="Commit">The commit.</param>
/// <param name="Change">How the commit changed the file, compared with its parent.</param>
/// <param name="Path">The file's path in the commit (the old path for a deletion).</param>
/// <param name="PreviousPath">The file's path in the parent when the commit renamed or copied it.</param>
public sealed record FileRevision(CommitSummary Commit, ChangeType Change, string Path, string? PreviousPath);

/// <summary>A page of the commits that changed a file, newest first, across renames.</summary>
/// <param name="Commit">Full id of the commit the history starts from.</param>
/// <param name="Path">The file's path in that commit.</param>
/// <param name="Revisions">The commits of the page.</param>
/// <param name="HasMore">More commits follow.</param>
public sealed record FileHistoryPage(string Commit, string Path, IReadOnlyList<FileRevision> Revisions, bool HasMore);

/// <summary>A page of the commits that changed a range of lines, newest first, across renames and moves.</summary>
/// <param name="Commit">Full id of the commit the history starts from.</param>
/// <param name="Path">The file's path in that commit.</param>
/// <param name="StartLine">First line of the range in that commit, from 1.</param>
/// <param name="EndLine">Last line of the range, after clamping to the end of the file.</param>
/// <param name="Commits">The commits of the page.</param>
/// <param name="HasMore">More commits follow.</param>
public sealed record LineHistoryPage(string Commit, string Path, int StartLine, int EndLine, IReadOnlyList<CommitSummary> Commits, bool HasMore);
