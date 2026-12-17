using Burl.Core.Parsing;
using Burl.Core.Repositories;

namespace Burl.Core.Refs;

/// <summary>Branches, remote-tracking branches and tags from <c>git for-each-ref</c>.</summary>
public static class RefService
{
    /// <summary>Local branches, then remote-tracking branches, then tags, each sorted by name.</summary>
    public static async Task<IReadOnlyList<GitRef>> ListAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var result = await repository.Runner.RunAsync(
            repository.Request("for-each-ref", "--format=" + RefParser.Format, "refs/heads", "refs/remotes", "refs/tags"),
            cancellationToken);
        return RefParser.Parse(result.StandardOutput.Span);
    }
}
