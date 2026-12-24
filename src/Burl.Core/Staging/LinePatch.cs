using Burl.Core.Diff;
using Burl.Core.Parsing;

namespace Burl.Core.Staging;

/// <summary>Which way selected lines move between the working tree, the index and HEAD.</summary>
public enum LineStagingDirection
{
    /// <summary>Changes of the working tree go into the index (<c>apply --cached</c> of an index→working tree patch).</summary>
    Stage,

    /// <summary>Changes of the index go back to HEAD (<c>apply --cached --reverse</c> of a HEAD→index patch).</summary>
    Unstage,
}

/// <summary>
/// Builds a patch of selected lines from the <c>git diff -U0</c> output of one file. The bytes of every line are
/// copied as git printed them, never decoded. Staging keeps unselected removals as context and drops unselected
/// additions; unstaging (applied in reverse) does the opposite, so in both cases only the selected lines change. A last
/// line without a newline gets one when lines follow it in the result: git would join them.
/// </summary>
public static class LinePatch
{
    /// <param name="diff">git's output for one file.</param>
    /// <param name="shown">The hunks the user saw; they must be the hunks of <paramref name="diff"/>.</param>
    /// <param name="removed">Selected removed lines, numbered on the old side.</param>
    /// <param name="added">Selected added lines, numbered on the new side.</param>
    /// <param name="direction">Whether the patch is applied forward (stage) or in reverse (unstage).</param>
    /// <returns>The patch, or <see langword="null"/> when no change is selected.</returns>
    /// <exception cref="DiffChangedException">The file's diff is no longer the one the user saw.</exception>
    /// <exception cref="ArgumentException">The diff cannot be split by lines (binary, new, deleted or renamed file), or a selected line is not a change.</exception>
    /// <exception cref="GitOutputException">git printed something that is not a diff.</exception>
    public static byte[]? Build(
        ReadOnlySpan<byte> diff,
        IReadOnlyList<Hunk> shown,
        IReadOnlyCollection<int> removed,
        IReadOnlyCollection<int> added,
        LineStagingDirection direction)
    {
        ArgumentNullException.ThrowIfNull(shown);
        ArgumentNullException.ThrowIfNull(removed);
        ArgumentNullException.ThrowIfNull(added);

        var file = Parse(diff);
        if (!file.Hunks.Select(hunk => hunk.Range).SequenceEqual(shown))
        {
            throw new DiffChangedException();
        }

        var removedSet = removed.ToHashSet();
        var addedSet = added.ToHashSet();
        var removedLines = file.Hunks.SelectMany(hunk => Enumerable.Range(hunk.Range.OldStart, hunk.Range.OldCount)).ToHashSet();
        var addedLines = file.Hunks.SelectMany(hunk => Enumerable.Range(hunk.Range.NewStart, hunk.Range.NewCount)).ToHashSet();
        if (!removedSet.IsSubsetOf(removedLines) || !addedSet.IsSubsetOf(addedLines))
        {
            throw new ArgumentException("A selected line is not one of the file's changes.");
        }

        var output = new MemoryStream();
        foreach (var line in file.Header)
        {
            output.Write(line);
        }

        var delta = 0;
        var any = false;
        foreach (var hunk in file.Hunks)
        {
            var emitted = EmitLines(hunk, removedSet, addedSet, direction, out var selected);
            if (selected == 0)
            {
                continue;
            }

            any = true;
            var oldCount = emitted.Count(line => line.Kind is (byte)'-' or (byte)' ');
            var newCount = emitted.Count(line => line.Kind is (byte)'+' or (byte)' ');
            int oldStart, newStart;
            if (direction == LineStagingDirection.Stage)
            {
                oldStart = hunk.Range.OldStart;
                newStart = First(hunk.Range.OldStart, hunk.Range.OldCount) + delta;
            }
            else
            {
                newStart = hunk.Range.NewStart;
                oldStart = First(hunk.Range.NewStart, hunk.Range.NewCount) - delta;
            }

            delta += newCount - oldCount;
            output.Write(System.Text.Encoding.ASCII.GetBytes($"@@ -{oldStart},{oldCount} +{newStart},{newCount} @@\n"));
            foreach (var line in emitted)
            {
                output.Write(line.Bytes);
            }
        }

        return any ? output.ToArray() : null;
    }

    /// <summary>
    /// The first line a range covers; a zero-length range of <c>-U0</c> names the line before it. The patch keeps the
    /// first line also for hunks that only remove lines: git starts to look for them there, and from the line before it
    /// would find an equal one when only the last line lacks its newline.
    /// </summary>
    private static int First(int start, int count) => count == 0 ? start + 1 : start;

    private static List<PatchLine> EmitLines(
        PatchHunk hunk,
        HashSet<int> removed,
        HashSet<int> added,
        LineStagingDirection direction,
        out int selected)
    {
        var emitted = new List<PatchLine>();
        var oldLine = hunk.Range.OldStart;
        var newLine = hunk.Range.NewStart;
        var keepMarker = false;
        selected = 0;
        foreach (var line in hunk.Lines)
        {
            switch (line.Kind)
            {
                case (byte)'-':
                    var removal = removed.Contains(oldLine++);
                    selected += removal ? 1 : 0;
                    keepMarker = removal || direction == LineStagingDirection.Stage;
                    if (keepMarker)
                    {
                        emitted.Add(removal ? line : line.As(' '));
                    }

                    break;
                case (byte)'+':
                    var addition = added.Contains(newLine++);
                    selected += addition ? 1 : 0;
                    keepMarker = addition || direction == LineStagingDirection.Unstage;
                    if (keepMarker)
                    {
                        emitted.Add(addition ? line : line.As(' '));
                    }

                    break;
                case (byte)'\\':
                    if (keepMarker)
                    {
                        emitted.Add(line);
                    }

                    break;
                default:
                    throw new GitOutputException("git diff -U0 printed a context line.");
            }
        }

        SeparateFromNextLine(emitted, direction);
        return emitted;
    }

    /// <summary>
    /// Old lines come before new ones, so an old last line without a newline can end up in front of others. Unstaging
    /// adds that line, so it only needs its newline; staging finds it in the index and has to replace it.
    /// </summary>
    private static void SeparateFromNextLine(List<PatchLine> emitted, LineStagingDirection direction)
    {
        var marker = emitted.FindIndex(line => line.Kind == (byte)'\\');
        if (marker < 0 || marker == emitted.Count - 1)
        {
            return;
        }

        var last = emitted[marker - 1];
        if (direction == LineStagingDirection.Stage && last.Kind == (byte)' ')
        {
            emitted[marker - 1] = last.As('-');
            emitted.Insert(marker + 1, last.As('+'));
        }
        else if (direction == LineStagingDirection.Unstage && emitted.Skip(marker).Any(line => line.Kind == (byte)' '))
        {
            emitted.RemoveAt(marker);
        }
    }

    private static PatchFile Parse(ReadOnlySpan<byte> diff)
    {
        var header = new List<byte[]>();
        var hunks = new List<PatchHunk>();
        while (!diff.IsEmpty)
        {
            var end = diff.IndexOf((byte)'\n');
            var line = end < 0 ? diff : diff[..(end + 1)];
            diff = end < 0 ? [] : diff[(end + 1)..];
            var bytes = end < 0 ? [.. line, (byte)'\n'] : line.ToArray();

            if (line.StartsWith("@@ "u8))
            {
                var range = HunkParser.Parse(line).Hunks[0];
                hunks.Add(new PatchHunk(range, []));
            }
            else if (hunks.Count > 0)
            {
                hunks[^1].Lines.Add(new PatchLine(bytes[0], bytes));
            }
            else if (line.StartsWith("diff --git "u8) || line.StartsWith("--- "u8) || line.StartsWith("+++ "u8))
            {
                header.Add(bytes);
            }
            else if (line.StartsWith("new file mode"u8) || line.StartsWith("deleted file mode"u8)
                || line.StartsWith("rename "u8) || line.StartsWith("copy "u8) || line.StartsWith("Binary files "u8)
                || line.StartsWith("GIT binary patch"u8))
            {
                throw new ArgumentException("Only the whole file can be staged or unstaged: it is new, deleted, renamed or binary.");
            }
        }

        if (header.Count == 0 && hunks.Count == 0)
        {
            return new PatchFile([], []);
        }

        if (header.Count != 3)
        {
            throw new GitOutputException("git diff printed an unexpected file header.");
        }

        return new PatchFile(header, hunks);
    }

    private sealed record PatchFile(List<byte[]> Header, List<PatchHunk> Hunks);

    private sealed record PatchHunk(Hunk Range, List<PatchLine> Lines);

    private sealed record PatchLine(byte Kind, byte[] Bytes)
    {
        public PatchLine As(char kind)
        {
            var bytes = (byte[])Bytes.Clone();
            bytes[0] = (byte)kind;
            return new PatchLine((byte)kind, bytes);
        }
    }
}

/// <summary>The file's diff is no longer the one the user selected lines in.</summary>
public sealed class DiffChangedException()
    : Exception("The file changed since its diff was shown. Look at the diff again and select the lines anew.");
