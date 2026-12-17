using System.Globalization;
using System.Text.RegularExpressions;
using Burl.Core.History;

namespace Burl.Core.Parsing;

/// <summary>
/// Reads <c>git log -L … -p --format=commit %H</c> line by line and keeps the hunks of one commit. Patch content lines
/// start with a space, <c>+</c>, <c>-</c> or <c>\</c>, so a line <c>commit &lt;id&gt;</c> always starts a commit.
/// </summary>
public sealed partial class LinePatchParser(string commit)
{
    private const string CommitPrefix = "commit ";

    private readonly List<PatchHunk> _hunks = [];
    private List<PatchLine>? _lines;
    private (int OldStart, int OldCount, int NewStart, int NewCount) _header;
    private int _oldLine;
    private int _newLine;
    private bool _inCommit;

    /// <summary>The commit was found and its patch has ended.</summary>
    public bool IsComplete { get; private set; }

    /// <summary>Whether the commit appeared in the output.</summary>
    public bool Found { get; private set; }

    /// <exception cref="GitOutputException">A hunk header is malformed.</exception>
    public void Feed(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (line.StartsWith(CommitPrefix, StringComparison.Ordinal))
        {
            CloseHunk();
            IsComplete |= _inCommit;
            _inCommit = !IsComplete && line.AsSpan(CommitPrefix.Length).SequenceEqual(commit);
            Found |= _inCommit;
            return;
        }

        if (!_inCommit)
        {
            return;
        }

        if (line.StartsWith("@@ ", StringComparison.Ordinal))
        {
            CloseHunk();
            var match = HunkHeader().Match(line);
            if (!match.Success)
            {
                throw new GitOutputException($"git printed the hunk header '{line}', which is not '@@ -a,b +c,d @@'.");
            }

            _header = (Number(match.Groups[1]), Count(match.Groups[2]), Number(match.Groups[3]), Count(match.Groups[4]));
            _oldLine = _header.OldStart;
            _newLine = _header.NewStart;
            _lines = [];
            return;
        }

        if (_lines is null || line.Length == 0)
        {
            return;
        }

        var text = line[1..].TrimEnd('\r');
        switch (line[0])
        {
            case ' ':
                _lines.Add(new PatchLine(PatchLineKind.Context, text, _oldLine++, _newLine++));
                break;
            case '+':
                _lines.Add(new PatchLine(PatchLineKind.Added, text, null, _newLine++));
                break;
            case '-':
                _lines.Add(new PatchLine(PatchLineKind.Deleted, text, _oldLine++, null));
                break;
            case '\\':
                break;
            default:
                CloseHunk();
                break;
        }
    }

    /// <summary>The commit's hunks once the output has been read to the end or <see cref="IsComplete"/>.</summary>
    public IReadOnlyList<PatchHunk> Complete()
    {
        CloseHunk();
        IsComplete |= _inCommit;
        _inCommit = false;
        return _hunks;
    }

    private void CloseHunk()
    {
        if (_lines is not null)
        {
            _hunks.Add(new PatchHunk(_header.OldStart, _header.OldCount, _header.NewStart, _header.NewCount, _lines));
            _lines = null;
        }
    }

    private static int Number(Group group) => int.Parse(group.ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture);

    private static int Count(Group group) => group.Success ? Number(group) : 1;

    [GeneratedRegex(@"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@")]
    private static partial Regex HunkHeader();
}
