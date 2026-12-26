using Burl.Core.Parsing;
using Burl.Core.Repositories;

namespace Burl.Core.Stashes;

/// <summary>The stashes of a repository, from <c>git stash list</c>, and those that are missing there after a power failure.</summary>
public static class StashService
{
    /// <summary>All stashes, newest first, after those that are not in the list of git.</summary>
    public static async Task<IReadOnlyList<StashEntry>> ListAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var named = UnlistedStashes.NamedAsync(repository, cancellationToken);
        var list = ReadListAsync(repository, cancellationToken);
        await Task.WhenAll(named, list);
        var missing = Missing(named.Result, list.Result);
        if (missing.Count == 0)
        {
            return list.Result;
        }

        // Another program may have added or deleted a stash between the two.
        missing = [.. missing.Intersect(await UnlistedStashes.NamedAsync(repository, cancellationToken), StringComparer.Ordinal)];
        var listed = await ReadListAsync(repository, cancellationToken);
        return [.. await UnlistedStashes.ReadAsync(repository, Missing(missing, listed), listed, cancellationToken), .. listed];
    }

    private static async Task<IReadOnlyList<StashEntry>> ReadListAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        var result = await repository.Runner.RunAsync(
            repository.Request("stash", "list", "-z", "--format=" + StashParser.Format),
            cancellationToken);
        return StashParser.Parse(result.StandardOutput.Span);
    }

    private static List<string> Missing(IEnumerable<string> named, IReadOnlyList<StashEntry> listed) =>
        [.. named.Except(listed.Select(stash => stash.Commit.Id), StringComparer.Ordinal)];
}
