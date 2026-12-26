using Burl.Core.Git;
using Burl.Core.Parsing;
using Burl.Core.Repositories;

namespace Burl.Core.Refs;

/// <summary>Branches, remote-tracking branches and tags from <c>git for-each-ref</c>.</summary>
public static class RefService
{
    private static readonly string[] Namespaces = ["refs/heads", "refs/remotes", "refs/tags"];

    /// <summary>All refs that point at a commit, and those that cannot be read.</summary>
    /// <exception cref="RefsDamagedException">git lost some of them without a word.</exception>
    public static async Task<RefList> ListAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        DamagedRefFiles.EnsureNone(repository);
        try
        {
            var (refs, ignored) = await ReadAsync(repository, Namespaces, cancellationToken);
            return new RefList(refs, ignored);
        }
        catch (GitCommandFailedException)
        {
            // git lists nothing when the object of one ref is missing, so the others are asked for by name.
            var all = await UnreadableRefService.CheckAsync(repository, cancellationToken);
            var unreadable = all.Unreadable.Where(r => IsListed(r.FullName)).ToList();
            if (unreadable.Count == 0)
            {
                throw;
            }

            var refs = new List<GitRef>();
            foreach (var names in PathBatches.Split(all.Readable.Where(IsListed)))
            {
                refs.AddRange((await ReadAsync(repository, names, cancellationToken)).Refs);
            }

            return new RefList(refs, unreadable);
        }
    }

    private static async Task<(IReadOnlyList<GitRef> Refs, IReadOnlyList<UnreadableRef> Ignored)> ReadAsync(
        RepositoryContext repository,
        IReadOnlyList<string> patterns,
        CancellationToken cancellationToken)
    {
        var result = await repository.Runner.RunAsync(
            repository.Request(["for-each-ref", "--format=" + RefParser.Format, .. patterns]),
            cancellationToken);
        return (RefParser.Parse(result.StandardOutput.Span), IgnoredRefParser.Parse(result.StandardError));
    }

    private static bool IsListed(string fullName) =>
        Array.Exists(Namespaces, prefix => fullName.StartsWith(prefix + "/", StringComparison.Ordinal));
}
