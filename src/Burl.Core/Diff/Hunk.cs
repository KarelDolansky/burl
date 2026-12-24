using Burl.Core.Content;

namespace Burl.Core.Diff;

/// <summary>
/// One hunk of a zero-context diff, in git's numbering: lines start at 1, and a side with count 0 is an empty range
/// placed after line <c>Start</c> (0 means before the first line).
/// </summary>
public sealed record Hunk(int OldStart, int OldCount, int NewStart, int NewCount);

/// <summary>Hunks of one file. Binary files have none; git only reports that they differ.</summary>
/// <param name="Hunks">The changed line ranges.</param>
/// <param name="IsBinary">Whether git compared the file as binary.</param>
/// <param name="Mode">The file mode of both versions when it changed.</param>
/// <param name="LineEndings">The line endings of the changed lines when they are not the same on both sides.</param>
/// <param name="IsConverted">Whether git compared another form of the file than the one that is shown: pointers of Git LFS, or what a filter makes of the working-tree file. Only the whole file can be staged then.</param>
public sealed record FileHunks(
    IReadOnlyList<Hunk> Hunks,
    bool IsBinary,
    ModeChange? Mode = null,
    LineEndingChange? LineEndings = null,
    bool IsConverted = false);

/// <summary>A changed file mode in git's octal notation, such as <c>100644</c> and <c>100755</c>.</summary>
public sealed record ModeChange(string Old, string New);

/// <summary>Changed line endings.</summary>
/// <param name="Old">Style of the old side.</param>
/// <param name="New">Style of the new side.</param>
/// <param name="Only">Whether nothing else changed in the text.</param>
public sealed record LineEndingChange(LineEndingStyle Old, LineEndingStyle New, bool Only);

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
