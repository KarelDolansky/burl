using Burl.Core.Diff;
using Burl.Core.Files;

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

/// <summary>A range of lines of a file at a commit, checked against the file.</summary>
/// <param name="File">The commit and the file's entry in its tree.</param>
/// <param name="StartLine">First line, from 1.</param>
/// <param name="EndLine">Last line, after clamping to the end of the file.</param>
public sealed record FileLineRange(CommitFile File, int StartLine, int EndLine);

/// <summary>A page of the commits that changed a range of lines, newest first, across renames and moves.</summary>
/// <param name="Commit">Full id of the commit the history starts from.</param>
/// <param name="Path">The file's path in that commit.</param>
/// <param name="StartLine">First line of the range in that commit, from 1.</param>
/// <param name="EndLine">Last line of the range, after clamping to the end of the file.</param>
/// <param name="Commits">The commits of the page.</param>
/// <param name="HasMore">More commits follow.</param>
public sealed record LineHistoryPage(string Commit, string Path, int StartLine, int EndLine, IReadOnlyList<CommitSummary> Commits, bool HasMore);

/// <summary>How a line of a patch relates to the two sides.</summary>
public enum PatchLineKind
{
    Context,
    Added,
    Deleted,
}

/// <summary>One line of a patch hunk.</summary>
/// <param name="Kind">Unchanged, added or deleted.</param>
/// <param name="Text">The line without its line break.</param>
/// <param name="OldLine">Line number in the parent; <see langword="null"/> for an added line.</param>
/// <param name="NewLine">Line number in the commit; <see langword="null"/> for a deleted line.</param>
public sealed record PatchLine(PatchLineKind Kind, string Text, int? OldLine, int? NewLine);

/// <summary>A hunk of a patch with its lines, in git's numbering.</summary>
public sealed record PatchHunk(int OldStart, int OldCount, int NewStart, int NewCount, IReadOnlyList<PatchLine> Lines);

/// <summary>How one commit changed a range of lines that <c>git log -L</c> tracks.</summary>
/// <param name="Commit">Full id of the commit.</param>
/// <param name="Hunks">The hunks of the range; text is decoded as UTF-8.</param>
public sealed record LineRangeDiff(string Commit, IReadOnlyList<PatchHunk> Hunks);
