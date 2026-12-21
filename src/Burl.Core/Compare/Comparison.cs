using Burl.Core.History;

namespace Burl.Core.Compare;

/// <summary>How two refs are compared, as in <c>git diff a..b</c> and <c>git diff a...b</c>.</summary>
public enum CompareMode
{
    /// <summary><c>a..b</c>: the files of <c>a</c> against those of <c>b</c>.</summary>
    TwoDot,

    /// <summary><c>a...b</c>: what <c>b</c> changed since it forked from <c>a</c> (from their merge base).</summary>
    ThreeDot,
}

/// <summary>Two refs compared: their commits, their merge base and the files that differ.</summary>
/// <param name="A">Full id of the commit of the first ref.</param>
/// <param name="B">Full id of the commit of the second ref.</param>
/// <param name="Mode">Two-dot or three-dot.</param>
/// <param name="MergeBase">Full id of the best common ancestor; <see langword="null"/> when the histories are unrelated.</param>
/// <param name="From">The commit the files are compared from: <see cref="A"/> (two-dot) or <see cref="MergeBase"/> (three-dot).</param>
/// <param name="Files">The files that differ from <see cref="From"/> to <see cref="B"/>, renames detected.</param>
public sealed record Comparison(string A, string B, CompareMode Mode, string? MergeBase, string From, IReadOnlyList<CommitFileChange> Files);
