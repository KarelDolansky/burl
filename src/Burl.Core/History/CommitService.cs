using Burl.Core.Parsing;
using Burl.Core.Repositories;

namespace Burl.Core.History;

/// <summary>One commit in detail, from <c>git show</c>.</summary>
public static class CommitService
{
    /// <summary>The commit the revision names, with its message, signature and the files it changed.</summary>
    /// <exception cref="RevisionNotFoundException">The revision does not name a commit.</exception>
    public static async Task<CommitDetail> GetAsync(RepositoryContext repository, string revision, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var id = await RevisionService.ResolveCommitAsync(repository, revision, cancellationToken)
            ?? throw new RevisionNotFoundException($"'{revision}' does not name a commit.");

        var result = await repository.Runner.RunAsync(
            repository.Request(["show", "--format=" + CommitDetailParser.Format, .. FileChangeCounts.Arguments, "-m", "--first-parent", id]),
            cancellationToken);
        return CommitDetailParser.Parse(result.StandardOutput.Span);
    }
}
