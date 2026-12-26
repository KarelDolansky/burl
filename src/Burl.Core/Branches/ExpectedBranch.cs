using System.Text;
using Burl.Core.Writing;

namespace Burl.Core.Branches;

/// <summary>Writes that the user was asked about by the name of the branch run only while that branch is checked out.</summary>
internal static class ExpectedBranch
{
    private const string Heads = "refs/heads/";
    private static readonly IReadOnlySet<int> SymbolicRefExitCodes = new HashSet<int> { 0, 1 };

    /// <param name="session">The write that is about to change the branch.</param>
    /// <param name="branch">Short name of the branch the user saw as the current one.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="BranchChangedException">Another branch is checked out now, or none.</exception>
    public static async Task EnsureAsync(WriteSession session, string branch, CancellationToken cancellationToken)
    {
        var head = await session.ReadAsync(["symbolic-ref", "--quiet", "HEAD"], SymbolicRefExitCodes, cancellationToken);
        var name = Encoding.UTF8.GetString(head.StandardOutput.Span).Trim();
        Ensure(branch, name.StartsWith(Heads, StringComparison.Ordinal) ? name[Heads.Length..] : null);
    }

    /// <exception cref="BranchChangedException">The names differ.</exception>
    public static void Ensure(string expected, string? current)
    {
        if (!string.Equals(expected, current, StringComparison.Ordinal))
        {
            throw new BranchChangedException(expected, current);
        }
    }
}

/// <summary>The branch the user was asked about is not the checked-out one any more.</summary>
public sealed class BranchChangedException(string expected, string? current)
    : Exception(current is null
        ? $"Nothing was done: it was meant for the branch '{expected}', but no branch is checked out now."
        : $"Nothing was done: it was meant for the branch '{expected}', but '{current}' is checked out now.");
