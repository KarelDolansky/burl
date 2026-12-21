using Burl.Core.Parsing;
using Burl.Core.Repositories;

namespace Burl.Core.History;

/// <summary>One commit in detail, from <c>git show</c>.</summary>
public static class CommitService
{
    private static readonly string[] FirstParentDiff = ["--format=", "-z", "-M", "-m", "--first-parent"];

    /// <summary>The commit the revision names, with its message, signature and the files it changed.</summary>
    /// <exception cref="RevisionNotFoundException">The revision does not name a commit.</exception>
    public static async Task<CommitDetail> GetAsync(RepositoryContext repository, string revision, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var id = await RevisionService.ResolveCommitAsync(repository, revision, cancellationToken)
            ?? throw new RevisionNotFoundException($"'{revision}' does not name a commit.");

        var header = repository.Runner.RunAsync(repository.Request("show", "-s", "--format=" + CommitDetailParser.Format, id), cancellationToken);
        var names = repository.Runner.RunAsync(repository.Request(["show", .. FirstParentDiff, "--name-status", id]), cancellationToken);
        var numbers = repository.Runner.RunAsync(repository.Request(["show", .. FirstParentDiff, "--numstat", id]), cancellationToken);
        await Task.WhenAll(header, names, numbers);

        var detail = CommitDetailParser.Parse(header.Result.StandardOutput.Span);
        var files = FileChangeCounts.Join(NameStatusParser.Parse(names.Result.StandardOutput.Span), numbers.Result.StandardOutput.Span);
        return detail with { Files = files };
    }
}
