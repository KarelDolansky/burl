using System.Text;
using Burl.Core.Worktrees;

namespace Burl.Core.Parsing;

/// <summary>
/// Parses <c>git worktree list --porcelain</c>: one attribute per line (<c>worktree &lt;path&gt;</c>, <c>HEAD</c>,
/// <c>branch</c>, <c>detached</c>, <c>bare</c>, <c>locked [reason]</c>, <c>prunable [reason]</c>), a blank line after
/// each worktree. With <c>-z</c> (git 2.36) attributes end in NUL instead, so paths and reasons may contain line
/// breaks. Unknown attributes, which newer git may add, are skipped.
/// </summary>
public static class WorktreeParser
{
    /// <param name="output">The output of git.</param>
    /// <param name="nulTerminated">The output was produced with <c>-z</c>.</param>
    /// <param name="isCurrent">Whether a worktree path is the one Burl has open.</param>
    /// <exception cref="GitOutputException">A worktree has no path or the output ends inside a worktree.</exception>
    public static IReadOnlyList<Worktree> Parse(ReadOnlySpan<byte> output, bool nulTerminated, Func<string, bool> isCurrent)
    {
        ArgumentNullException.ThrowIfNull(isCurrent);
        var separator = nulTerminated ? '\0' : '\n';
        var text = Encoding.UTF8.GetString(output);
        if (text.Length > 0 && text[^1] != separator)
        {
            throw new GitOutputException("git worktree list ended inside a worktree.");
        }

        var worktrees = new List<Worktree>();
        var attributes = new List<string>();
        foreach (var line in text.Split(separator))
        {
            if (line.Length > 0)
            {
                attributes.Add(line);
            }
            else if (attributes.Count > 0)
            {
                worktrees.Add(ToWorktree(attributes, isMain: worktrees.Count == 0, isCurrent));
                attributes.Clear();
            }
        }

        if (attributes.Count > 0)
        {
            throw new GitOutputException("git worktree list ended without the blank line that closes a worktree.");
        }

        return worktrees;
    }

    private static Worktree ToWorktree(List<string> attributes, bool isMain, Func<string, bool> isCurrent)
    {
        string? path = null;
        string? head = null;
        string? branch = null;
        string? lockReason = null;
        bool bare = false, detached = false, locked = false, prunable = false;
        foreach (var attribute in attributes)
        {
            var space = attribute.IndexOf(' ', StringComparison.Ordinal);
            var (name, value) = space < 0 ? (attribute, null) : (attribute[..space], attribute[(space + 1)..]);
            switch (name)
            {
                case "worktree":
                    path = value;
                    break;
                case "HEAD":
                    head = value;
                    break;
                case "branch":
                    branch = value;
                    break;
                case "bare":
                    bare = true;
                    break;
                case "detached":
                    detached = true;
                    break;
                case "locked":
                    locked = true;
                    lockReason = value;
                    break;
                case "prunable":
                    prunable = true;
                    break;
            }
        }

        if (string.IsNullOrEmpty(path))
        {
            throw new GitOutputException("git worktree list printed a worktree without its path.");
        }

        return new Worktree(
            path,
            head is null || IsZero(head) ? null : head,
            branch,
            isMain,
            bare,
            detached,
            locked,
            lockReason,
            prunable,
            isCurrent(path));
    }

    private static bool IsZero(string objectId) => objectId.All(c => c == '0');
}
