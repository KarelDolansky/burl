using System.Text;
using System.Threading.Channels;
using Burl.Core.Git;
using Burl.Core.Parsing;

namespace Burl.Core.Repositories;

/// <summary>Path lists from <c>git ls-files</c>: tracked files for quick-open, the contents of untracked directories.</summary>
public static class FileListService
{
    /// <summary>Tracked paths in index order, read while git is still listing them. A conflicted path is listed once.</summary>
    /// <exception cref="ArgumentException">The repository is bare.</exception>
    public static IAsyncEnumerable<string> ListTrackedAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        RequireWorkingTree(repository);
        return GitOutputReader.ReadAsync<string>(repository.Runner, repository.Request("ls-files", "-z"), ReadPathsAsync, cancellationToken);
    }

    /// <summary>Untracked, not ignored files below <paramref name="directory"/>, recursively.</summary>
    /// <exception cref="ArgumentException">The repository is bare.</exception>
    /// <exception cref="InvalidRepositoryPathException">The directory is not allowed.</exception>
    public static async Task<IReadOnlyList<string>> ListUntrackedAsync(RepositoryContext repository, string directory, CancellationToken cancellationToken)
    {
        RequireWorkingTree(repository);
        directory = RepositoryPath.ValidateDirectory(directory);
        var result = await repository.Runner.RunAsync(
            repository.Request("ls-files", "-z", "--others", "--exclude-standard", "--", directory + "/"),
            cancellationToken);
        var paths = new List<string>();
        foreach (var range in result.StandardOutput.Span.Split((byte)0))
        {
            var path = result.StandardOutput.Span[range];
            if (!path.IsEmpty)
            {
                paths.Add(Encoding.UTF8.GetString(path));
            }
        }

        return paths;
    }

    private static async Task ReadPathsAsync(Stream output, ChannelWriter<string> writer, CancellationToken cancellationToken)
    {
        string? previous = null;
        await foreach (var path in NulFieldReader.ReadAsync(output, cancellationToken))
        {
            if (path != previous)
            {
                await writer.WriteAsync(path, cancellationToken);
                previous = path;
            }
        }
    }

    private static void RequireWorkingTree(RepositoryContext repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (repository.IsBare)
        {
            throw new ArgumentException("A bare repository has no working tree.");
        }
    }
}
