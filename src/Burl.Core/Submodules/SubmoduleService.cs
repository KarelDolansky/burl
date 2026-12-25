using System.Text;
using Burl.Core.Git;
using Burl.Core.Parsing;
using Burl.Core.Repositories;

namespace Burl.Core.Submodules;

/// <summary>The submodules of a repository, from <c>git submodule status</c>.</summary>
public static class SubmoduleService
{
    private const int ParallelReads = 4;

    private static ReadOnlySpan<byte> SubmoduleMode => "160000 "u8;

    /// <summary>
    /// The submodules in the index, in path order; none in a bare repository. git gives up at the first one it cannot
    /// read (a repository added without <c>.gitmodules</c>, say); then each is asked for on its own. So it is without a
    /// <c>.gitmodules</c>: most repositories have no submodules, and <c>git submodule</c> is a slow shell script.
    /// </summary>
    public static async Task<IReadOnlyList<Submodule>> ListAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (repository.WorkingTree is not { } workingTree)
        {
            return [];
        }

        if ((await repository.Files.ExistingAsync([repository.Files.Combine(workingTree, ".gitmodules")], cancellationToken)).Count == 0)
        {
            return await ListOneByOneAsync(repository, cancellationToken);
        }

        try
        {
            var result = await repository.Runner.RunAsync(repository.Request("submodule", "status"), cancellationToken);
            return SubmoduleStatusParser.Parse(result.StandardOutput.Span);
        }
        catch (GitCommandFailedException)
        {
            return await ListOneByOneAsync(repository, cancellationToken);
        }
    }

    private static async Task<IReadOnlyList<Submodule>> ListOneByOneAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        var index = await repository.Runner.RunAsync(repository.Request("ls-files", "--stage", "-z"), cancellationToken);
        var recorded = ParseSubmodules(index.StandardOutput.Span);
        var submodules = new Submodule[recorded.Count];
        await Parallel.ForAsync(
            0,
            recorded.Count,
            new ParallelOptions { MaxDegreeOfParallelism = ParallelReads, CancellationToken = cancellationToken },
            async (i, token) => submodules[i] = await ReadAsync(repository, recorded[i].Path, recorded[i].Commit, token));
        return submodules;
    }

    private static async Task<Submodule> ReadAsync(RepositoryContext repository, string path, string commit, CancellationToken cancellationToken)
    {
        try
        {
            var result = await repository.Runner.RunAsync(repository.Request("submodule", "status", "--", path), cancellationToken);
            return SubmoduleStatusParser.Parse(result.StandardOutput.Span) is [var submodule]
                ? submodule
                : throw new GitOutputException($"git submodule status did not print one line for '{path}'.");
        }
        catch (GitCommandFailedException failed)
        {
            return new Submodule(path, commit, SubmoduleCheckoutState.Unreadable, Description: null, failed.StandardError.Trim());
        }
    }

    /// <summary>The submodules of <c>ls-files --stage -z</c> entries: <c>&lt;mode&gt; &lt;object&gt; &lt;stage&gt;\t&lt;path&gt;</c>, one per path.</summary>
    internal static IReadOnlyList<(string Path, string Commit)> ParseSubmodules(ReadOnlySpan<byte> output)
    {
        var submodules = new List<(string Path, string Commit)>();
        foreach (var range in output.Split((byte)0))
        {
            if (!output[range].StartsWith(SubmoduleMode))
            {
                continue;
            }

            var entry = Encoding.UTF8.GetString(output[range]);
            var tab = entry.IndexOf('\t', StringComparison.Ordinal);
            var path = entry[(tab + 1)..];
            if (submodules.Count == 0 || submodules[^1].Path != path)
            {
                submodules.Add((path, entry[SubmoduleMode.Length..tab].Split(' ')[0]));
            }
        }

        return submodules;
    }
}
