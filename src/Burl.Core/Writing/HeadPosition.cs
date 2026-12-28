using System.Text;
using Burl.Core.Branches;
using Burl.Core.Committing;
using Burl.Core.Git;

namespace Burl.Core.Writing;

/// <summary>
/// What HEAD names. A write looks at the branch and its files before it starts git, which then works on whatever is checked
/// out: a <c>reset</c> or <c>commit --amend</c> would replace the commits of another branch that a terminal has switched to
/// meanwhile.
/// </summary>
/// <param name="Commit">Full id of the commit; empty before the first one, or when git cannot tell.</param>
/// <param name="Name">Full name of the current branch, or <c>HEAD</c>; empty like <paramref name="Commit"/>.</param>
internal sealed record HeadPosition(string Commit, string Name)
{
    private const string Heads = "refs/heads/";
    private const string Detached = "HEAD";
    private static readonly string[] Command = ["rev-parse", "HEAD", "--symbolic-full-name", "HEAD"];
    private static readonly IReadOnlySet<int> ExitCodes = new HashSet<int> { 0, 128 };

    public bool HasCommit => Commit.Length > 0;

    /// <summary>The current branch as <c>git status</c> names it; null when none is checked out.</summary>
    public string? Branch => Name == Detached ? null : ShortName(Name);

    /// <param name="name">Full name of what HEAD points to; empty when it points to a commit.</param>
    /// <returns>The name of the branch; null for an empty one.</returns>
    public static string? ShortName(string name) =>
        name.Length == 0 ? null
        : name.StartsWith(Heads, StringComparison.Ordinal) ? name[Heads.Length..]
        : name;

    public static async Task<HeadPosition> ReadAsync(WriteSession session, CancellationToken cancellationToken)
    {
        var result = await session.ReadAsync(Command, ExitCodes, cancellationToken);
        return Encoding.UTF8.GetString(result.StandardOutput.Span).Split('\n') is [var commit, var name, ..] && result.ExitCode == 0
            ? new HeadPosition(commit, name)
            : new HeadPosition(string.Empty, string.Empty);
    }

    /// <param name="now">What HEAD names right before git starts.</param>
    /// <exception cref="BranchChangedException">Another branch is checked out.</exception>
    /// <exception cref="HeadMovedException">The branch is at another commit.</exception>
    public void EnsureIsStill(HeadPosition now)
    {
        if (Name != now.Name && Branch is { } branch)
        {
            throw new BranchChangedException(branch, now.Branch);
        }

        if (this != now)
        {
            throw new HeadMovedException();
        }
    }
}
