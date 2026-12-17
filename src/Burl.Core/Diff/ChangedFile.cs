namespace Burl.Core.Diff;

/// <summary>The status letter of <c>git diff --name-status</c>.</summary>
public enum ChangeType
{
    Added,
    Copied,
    Deleted,
    Modified,
    Renamed,
    TypeChanged,
    Unmerged,
}

/// <summary>A file that differs between two sides.</summary>
/// <param name="Type">How it changed.</param>
/// <param name="Path">Repository-relative path on the new side (the old side for a deletion).</param>
/// <param name="OriginalPath">Path on the old side of a rename or copy.</param>
/// <param name="Similarity">Renames and copies: similarity in percent.</param>
public sealed record ChangedFile(ChangeType Type, string Path, string? OriginalPath = null, int? Similarity = null);
