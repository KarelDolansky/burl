namespace Burl.Core.Diff;

/// <summary>
/// One hunk of a zero-context diff, in git's numbering: lines start at 1, and a side with count 0 is an empty range
/// placed after line <c>Start</c> (0 means before the first line).
/// </summary>
public sealed record Hunk(int OldStart, int OldCount, int NewStart, int NewCount);

/// <summary>Hunks of one file. Binary files have none; git only reports that they differ.</summary>
public sealed record FileHunks(IReadOnlyList<Hunk> Hunks, bool IsBinary);

public enum WhitespaceMode
{
    /// <summary>Whitespace changes count.</summary>
    None,

    /// <summary><c>--ignore-space-at-eol</c>.</summary>
    IgnoreAtLineEnd,

    /// <summary><c>-w</c>.</summary>
    IgnoreAll,

    /// <summary><c>-w --ignore-blank-lines</c>.</summary>
    IgnoreAllAndBlankLines,
}
