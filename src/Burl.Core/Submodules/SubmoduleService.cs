using Burl.Core.Parsing;
using Burl.Core.Repositories;

namespace Burl.Core.Submodules;

/// <summary>The submodules of a repository, from <c>git submodule status</c>.</summary>
public static class SubmoduleService
{
    /// <summary>The submodules listed in <c>.gitmodules</c> and the index, in path order; none in a bare repository.</summary>
    public static async Task<IReadOnlyList<Submodule>> ListAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (repository.IsBare)
        {
            return [];
        }

        var result = await repository.Runner.RunAsync(repository.Request("submodule", "status"), cancellationToken);
        return SubmoduleStatusParser.Parse(result.StandardOutput.Span);
    }
}
