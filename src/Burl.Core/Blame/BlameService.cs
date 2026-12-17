using System.Text;
using System.Threading.Channels;
using Burl.Core.Files;
using Burl.Core.Git;
using Burl.Core.Parsing;
using Burl.Core.Repositories;

namespace Burl.Core.Blame;

/// <summary>Annotates a file at a commit with <c>git blame --incremental</c>, streamed so large files fill in progressively.</summary>
public static class BlameService
{
    /// <summary>The commit a revision names, after checking that <paramref name="path"/> is a file there.</summary>
    /// <exception cref="RevisionNotFoundException">The revision does not name a commit.</exception>
    /// <exception cref="PathNotFoundException">The path is not a file at that commit.</exception>
    /// <exception cref="InvalidRepositoryPathException">The path is not allowed.</exception>
    public static async Task<string> ResolveAsync(RepositoryContext repository, string revision, string path, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        path = RepositoryPath.Validate(path);
        var commit = await RevisionService.ResolveCommitAsync(repository, revision, cancellationToken)
            ?? throw new RevisionNotFoundException($"'{revision}' does not name a commit.");
        var listed = await repository.Runner.RunAsync(repository.Request("ls-tree", "-z", "-l", commit, "--", path), cancellationToken);
        var entry = TreeParser.Parse(listed.StandardOutput.Span).FirstOrDefault(candidate => candidate.Path == path);
        if (entry is null || entry.Kind is TreeEntryKind.Directory or TreeEntryKind.Submodule)
        {
            throw new PathNotFoundException($"'{path}' is not a file at {commit[..12]}.");
        }

        return commit;
    }

    /// <summary>
    /// The chunks of <paramref name="path"/> at <paramref name="commit"/> (a full id from <see cref="ResolveAsync"/>),
    /// while git finds them. Renames are followed as git blame does.
    /// </summary>
    public static IAsyncEnumerable<BlameChunk> StreamAsync(RepositoryContext repository, string commit, string path, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        path = RepositoryPath.Validate(path);
        return GitOutputReader.ReadAsync<BlameChunk>(
            repository.Runner,
            repository.Request("blame", "--incremental", commit, "--", path),
            ReadChunksAsync,
            cancellationToken);
    }

    private static async Task ReadChunksAsync(Stream output, ChannelWriter<BlameChunk> writer, CancellationToken cancellationToken)
    {
        var parser = new BlameParser();
        using var reader = new StreamReader(output, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (parser.Feed(line) is { } chunk)
            {
                await writer.WriteAsync(chunk, cancellationToken);
            }
        }

        parser.Complete();
    }
}
