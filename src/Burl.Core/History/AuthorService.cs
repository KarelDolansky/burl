using System.Text;
using Burl.Core.Repositories;

namespace Burl.Core.History;

/// <summary>An author of commits, identified by e-mail.</summary>
/// <param name="Name">The name of the author's newest commit.</param>
/// <param name="Email">E-mail, as <c>.mailmap</c> maps it.</param>
/// <param name="Commits">Commits by this e-mail on all refs.</param>
public sealed record Author(string Name, string Email, int Commits);

/// <summary>The authors of a repository and the user's own e-mail.</summary>
/// <param name="All">Authors, most commits first.</param>
/// <param name="Me">
/// The configured <c>user.email</c>, or what <c>.mailmap</c> makes of it in the user's commits; <see langword="null"/>
/// when not set.
/// </param>
public sealed record Authors(IReadOnlyList<Author> All, string? Me);

/// <summary>Who wrote the commits reachable from any branch, remote-tracking branch, tag or HEAD.</summary>
public static class AuthorService
{
    public static async Task<Authors> ListAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var me = await MeAsync(repository, cancellationToken);
        var revisions = await RevisionArguments.ResolveAsync(repository, [], allRefs: true, cancellationToken);
        var authors = new Dictionary<string, (string Name, int Commits)>(StringComparer.OrdinalIgnoreCase);
        var result = await repository.Runner.RunAsync(
            repository.Request(["log", "-z", "--format=tformat:%aN%x00%aE%x00%ae", .. revisions, "--"]),
            cancellationToken);
        var output = result.StandardOutput.Span;
        if (!output.IsEmpty)
        {
            var fields = Encoding.UTF8.GetString(output[..^1]).Split('\0');
            string? mapped = null;
            for (var i = 0; i + 2 < fields.Length; i += 3)
            {
                var email = fields[i + 1];
                authors[email] = authors.TryGetValue(email, out var known)
                    ? (known.Name, known.Commits + 1)
                    : (fields[i], 1);
                if (mapped is null && string.Equals(fields[i + 2], me, StringComparison.OrdinalIgnoreCase))
                {
                    mapped = email;
                }
            }

            me = mapped ?? me;
        }

        return new Authors(
            [.. authors
                .Select(a => new Author(a.Value.Name, a.Key, a.Value.Commits))
                .OrderByDescending(a => a.Commits)
                .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)],
            me);
    }

    private static async Task<string?> MeAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        var result = await repository.Runner.RunAsync(
            repository.Request("config", "--get", "user.email") with { SuccessExitCodes = new HashSet<int> { 0, 1 } },
            cancellationToken);
        var email = Encoding.UTF8.GetString(result.StandardOutput.Span).Trim();
        return email.Length == 0 ? null : email;
    }
}
