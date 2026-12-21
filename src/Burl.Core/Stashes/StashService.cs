using Burl.Core.Parsing;
using Burl.Core.Repositories;

namespace Burl.Core.Stashes;

/// <summary>The stashes of a repository, from <c>git stash list</c>.</summary>
public static class StashService
{
    /// <summary>All stashes, newest first.</summary>
    public static async Task<IReadOnlyList<StashEntry>> ListAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var result = await repository.Runner.RunAsync(
            repository.Request("stash", "list", "-z", "--format=" + StashParser.Format),
            cancellationToken);
        return StashParser.Parse(result.StandardOutput.Span);
    }
}
