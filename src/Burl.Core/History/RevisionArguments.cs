using Burl.Core.Repositories;

namespace Burl.Core.History;

/// <summary>Turns revision expressions from a request into <c>git log</c> arguments that name only resolved commit ids.</summary>
public static class RevisionArguments
{
    private static readonly string[] AllRefArguments = ["--branches", "--remotes", "--tags"];

    /// <summary>
    /// The start points of a history: each revision (<c>A</c>, <c>^A</c>, <c>A..B</c>, <c>A...B</c>; an empty side
    /// of a range is HEAD) resolved to a commit id, and the ref options for <paramref name="allRefs"/>.
    /// </summary>
    /// <returns>An empty list when nothing is asked for and HEAD is unborn: the history is empty.</returns>
    /// <exception cref="RevisionNotFoundException">A revision does not name a commit.</exception>
    public static async Task<IReadOnlyList<string>> ResolveAsync(
        RepositoryContext repository,
        IReadOnlyList<string> revisions,
        bool allRefs,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(revisions);
        var arguments = new List<string>();
        foreach (var revision in revisions)
        {
            arguments.AddRange(await ResolveOneAsync(repository, revision, cancellationToken));
        }

        if (allRefs)
        {
            arguments.AddRange(AllRefArguments);
        }

        if (revisions.Count == 0 || allRefs)
        {
            var head = await RevisionService.ResolveCommitAsync(repository, "HEAD", cancellationToken);
            if (head is not null)
            {
                arguments.Add(head);
            }
        }

        return arguments;
    }

    private static async Task<IReadOnlyList<string>> ResolveOneAsync(RepositoryContext repository, string revision, CancellationToken cancellationToken)
    {
        var symmetric = revision.IndexOf("...", StringComparison.Ordinal);
        if (symmetric >= 0)
        {
            var left = await ResolveAsync(repository, revision[..symmetric], revision, cancellationToken);
            var right = await ResolveAsync(repository, revision[(symmetric + 3)..], revision, cancellationToken);
            return [$"{left}...{right}"];
        }

        var range = revision.IndexOf("..", StringComparison.Ordinal);
        if (range >= 0)
        {
            var from = await ResolveAsync(repository, revision[..range], revision, cancellationToken);
            var to = await ResolveAsync(repository, revision[(range + 2)..], revision, cancellationToken);
            return ["^" + from, to];
        }

        return revision.StartsWith('^')
            ? ["^" + await ResolveExactAsync(repository, revision[1..], revision, cancellationToken)]
            : [await ResolveExactAsync(repository, revision, revision, cancellationToken)];
    }

    /// <summary>A side of a range; an empty side is HEAD.</summary>
    private static Task<string> ResolveAsync(RepositoryContext repository, string side, string revision, CancellationToken cancellationToken) =>
        ResolveExactAsync(repository, side.Length == 0 ? "HEAD" : side, revision, cancellationToken);

    private static async Task<string> ResolveExactAsync(RepositoryContext repository, string name, string revision, CancellationToken cancellationToken) =>
        await RevisionService.ResolveCommitAsync(repository, name, cancellationToken)
        ?? throw new RevisionNotFoundException($"'{revision}' does not name a commit.");
}
