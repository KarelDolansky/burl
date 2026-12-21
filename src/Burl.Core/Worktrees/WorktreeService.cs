using Burl.Core.Parsing;
using Burl.Core.Repositories;

namespace Burl.Core.Worktrees;

/// <summary>The working trees of a repository, from <c>git worktree list</c>.</summary>
public static class WorktreeService
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>The main working tree (or the bare repository) first, then the linked ones in git's order.</summary>
    public static async Task<IReadOnlyList<Worktree>> ListAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var nul = repository.Capabilities.WorktreeListNul;
        var result = await repository.Runner.RunAsync(
            repository.Request(nul ? ["worktree", "list", "--porcelain", "-z"] : ["worktree", "list", "--porcelain"]),
            cancellationToken);
        var current = Normalise(repository.CommandDirectory);
        return WorktreeParser.Parse(result.StandardOutput.Span, nul, path => string.Equals(Normalise(path), current, PathComparison));
    }

    private static string Normalise(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}
