using System.Text;
using Burl.Core.Git;

namespace Burl.Core.Repositories;

/// <summary>Resolves revisions and checks paths, for validating command-line targets.</summary>
public static class RevisionService
{
    /// <summary>The full commit id of any git revision expression (<c>HEAD~3</c>, <c>@{u}</c>, a tag, a short id).</summary>
    /// <returns><see langword="null"/> when the expression does not name a commit.</returns>
    public static async Task<string?> ResolveCommitAsync(RepositoryContext repository, string revision, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (string.IsNullOrWhiteSpace(revision) || revision.StartsWith('-') || revision.Any(char.IsControl))
        {
            return null;
        }

        if (!IsReadFromObjects(revision))
        {
            return await RevParseAsync(repository, revision + "^{commit}", cancellationToken);
        }

        try
        {
            return (await repository.Objects.GetInfoAsync(revision + "^{commit}", cancellationToken))?.ObjectId;
        }
        catch (GitCommandFailedException)
        {
            // cat-file ends at a damaged object. It is no commit then, but any other failure is not an answer.
            if (await RevParseAsync(repository, revision, cancellationToken) is null)
            {
                throw;
            }

            return null;
        }
    }

    private static async Task<string?> RevParseAsync(RepositoryContext repository, string revision, CancellationToken cancellationToken)
    {
        var result = await repository.Runner.RunAsync(
            repository.Request("rev-parse", "--verify", "--quiet", revision) with { SuccessExitCodes = new HashSet<int> { 0, 1, 128 } },
            cancellationToken);
        var output = Encoding.UTF8.GetString(result.StandardOutput.Span).Trim();
        return result.ExitCode == 0 && output.Length > 0 ? output : null;
    }

    /// <summary>The path (file or directory) is in the working tree, the index or the given commit.</summary>
    /// <exception cref="InvalidRepositoryPathException">The path is not allowed.</exception>
    public static async Task<bool> IsKnownPathAsync(RepositoryContext repository, string path, string? commit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        path = RepositoryPath.Validate(path);
        if (repository.WorkingTree is { } workingTree)
        {
            var files = repository.Files;
            if (repository.IsRemote
                ? (await files.ExistingAsync([files.Combine(workingTree, path)], cancellationToken)).Count > 0
                : LocalPathExists(RepositoryPath.ResolveInWorkingTree(workingTree, path)))
            {
                return true;
            }

            if (await HasOutputAsync(repository, ["ls-files", "-z", "--", path], cancellationToken))
            {
                return true;
            }
        }

        return commit is not null && await HasOutputAsync(repository, ["ls-tree", "-r", "--name-only", "-z", commit, "--", path], cancellationToken);
    }

    /// <summary>
    /// HEAD, a full ref name (or what follows from it) or a full id. The process that reads the objects looks them up
    /// again for every request; it reads the config only once, which other expressions depend on (<c>@{u}</c>).
    /// </summary>
    private static bool IsReadFromObjects(string revision) =>
        revision == "HEAD"
        || revision.StartsWith("refs/", StringComparison.Ordinal)
        || (revision.Length is 40 or 64 && revision.All(char.IsAsciiHexDigit));

    private static bool LocalPathExists(string location) => File.Exists(location) || Directory.Exists(location);

    private static async Task<bool> HasOutputAsync(RepositoryContext repository, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var result = await repository.Runner.RunAsync(repository.Request(arguments), cancellationToken);
        return !result.StandardOutput.IsEmpty;
    }
}
