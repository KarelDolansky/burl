using System.Text;
using Burl.Core.History;
using Burl.Core.Repositories;

namespace Burl.Core.Compare;

/// <summary>Compares two refs (plan section 5, Compare): <c>git merge-base</c> and <c>git diff</c> between commits.</summary>
public static class CompareService
{
    /// <exception cref="RevisionNotFoundException">A revision does not name a commit.</exception>
    /// <exception cref="ArgumentException">Three-dot comparison of histories without a common ancestor.</exception>
    public static async Task<Comparison> CompareAsync(
        RepositoryContext repository,
        string a,
        string b,
        CompareMode mode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var commits = await Task.WhenAll(ResolveAsync(repository, a, cancellationToken), ResolveAsync(repository, b, cancellationToken));
        var (first, second) = (commits[0], commits[1]);
        var mergeBase = await MergeBaseAsync(repository, first, second, cancellationToken);
        var from = mode == CompareMode.TwoDot
            ? first
            : mergeBase ?? throw new ArgumentException($"'{a}' and '{b}' have no common ancestor, so they cannot be compared from a merge base.");

        var result = await repository.Runner.RunAsync(
            repository.Request(["diff", .. FileChangeCounts.Arguments, from, second, "--"]),
            cancellationToken);
        return new Comparison(first, second, mode, mergeBase, from, FileChangeCounts.Parse(result.StandardOutput.Span));
    }

    private static async Task<string> ResolveAsync(RepositoryContext repository, string revision, CancellationToken cancellationToken) =>
        await RevisionService.ResolveCommitAsync(repository, revision, cancellationToken)
            ?? throw new RevisionNotFoundException($"'{revision}' does not name a commit.");

    /// <summary>The best common ancestor of two commits; <see langword="null"/> when their histories are unrelated.</summary>
    public static async Task<string?> MergeBaseAsync(RepositoryContext repository, string a, string b, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var result = await repository.Runner.RunAsync(
            repository.Request("merge-base", a, b) with { SuccessExitCodes = new HashSet<int> { 0, 1 } },
            cancellationToken);
        var output = Encoding.UTF8.GetString(result.StandardOutput.Span).Trim();
        return result.ExitCode == 0 && output.Length > 0 ? output : null;
    }
}
