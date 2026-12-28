using System.Text;
using Burl.Core.Repositories;
using Burl.Core.Writing;

namespace Burl.Core.Branches;

/// <summary>
/// Writes to the current branch run only on the one that the user saw as current. The commit alone does not tell: several
/// branches can be at the same one, for example right after a new branch was created.
/// </summary>
internal static class ExpectedBranch
{
    private static readonly IReadOnlySet<int> SymbolicRefExitCodes = new HashSet<int> { 0, 1 };

    /// <param name="session">The write that is about to change the branch.</param>
    /// <param name="branch">Name of the branch the user saw as the current one, as <c>git status</c> has it; null when none was checked out.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="BranchChangedException">Another branch is checked out now, or none.</exception>
    /// <exception cref="HeadUnreadableException">git cannot read the current branch.</exception>
    public static async Task EnsureAsync(WriteSession session, string? branch, CancellationToken cancellationToken)
    {
        if (session.Head is { HasCommit: true } head)
        {
            Ensure(branch, head.Branch);
            return;
        }

        if (await UnreadableHead.FindAsync(session.Repository, cancellationToken) is { } unreadable)
        {
            throw unreadable;
        }

        var name = await session.ReadAsync(["symbolic-ref", "--quiet", "HEAD"], SymbolicRefExitCodes, cancellationToken);
        Ensure(branch, HeadPosition.ShortName(Encoding.UTF8.GetString(name.StandardOutput.Span).Trim()));
    }

    /// <exception cref="BranchChangedException">The names differ.</exception>
    public static void Ensure(string? expected, string? current)
    {
        if (!string.Equals(expected, current, StringComparison.Ordinal))
        {
            throw new BranchChangedException(expected, current);
        }
    }
}

/// <summary>The branch the user was asked about is not the checked-out one any more.</summary>
public sealed class BranchChangedException(string? expected, string? current)
    : Exception($"Nothing was done: it was meant for {(expected is null ? "a commit without a branch" : $"the branch '{expected}'")}, but {(current is null ? "no branch" : $"'{current}'")} is checked out now.");
