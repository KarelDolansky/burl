using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Burl.Core.Files;
using Burl.Core.Git;
using Burl.Core.Parsing;
using Burl.Core.Repositories;

namespace Burl.Core.Blame;

/// <summary>Annotates a file at a commit with <c>git blame --incremental</c>, streamed so large files fill in progressively.</summary>
public static partial class BlameService
{
    /// <summary>The commit a revision names, after checking that <paramref name="path"/> is a file there.</summary>
    /// <exception cref="RevisionNotFoundException">The revision does not name a commit.</exception>
    /// <exception cref="PathNotFoundException">The path is not a file at that commit.</exception>
    /// <exception cref="InvalidRepositoryPathException">The path is not allowed.</exception>
    public static async Task<string> ResolveAsync(RepositoryContext repository, string revision, string path, CancellationToken cancellationToken) =>
        (await TreeService.ResolveFileAsync(repository, revision, path, cancellationToken)).Commit;

    /// <summary>
    /// The chunks of <paramref name="path"/> at <paramref name="commit"/> (a full id from <see cref="ResolveAsync"/>),
    /// while git finds them. Renames are followed as git blame does. The lists of commits to look through
    /// (<c>blame.ignoreRevsFile</c>, and since git 2.98 <c>.git-blame-ignore-revs</c>) do not count when git cannot read
    /// one of them: a user can have set a file that only some repositories have, and a wrong line stops git too.
    /// </summary>
    public static IAsyncEnumerable<BlameChunk> StreamAsync(RepositoryContext repository, string commit, string path, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        path = RepositoryPath.Validate(path);
        return StreamWithListsAsync(repository, commit, path, cancellationToken);
    }

    private static async IAsyncEnumerable<BlameChunk> StreamWithListsAsync(
        RepositoryContext repository, string commit, string path, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using (var chunks = ReadAsync(repository, ["--incremental", commit, "--", path], cancellationToken).GetAsyncEnumerator(cancellationToken))
        {
            // git reads the lists before it writes anything.
            var isReadable = true;
            var hasChunk = false;
            try
            {
                hasChunk = await chunks.MoveNextAsync();
            }
            catch (GitCommandFailedException failed) when (UnreadableList().IsMatch(failed.StandardError))
            {
                isReadable = false;
            }

            while (hasChunk)
            {
                yield return chunks.Current;
                hasChunk = await chunks.MoveNextAsync();
            }

            if (isReadable)
            {
                yield break;
            }
        }

        await foreach (var chunk in ReadAsync(repository, ["--no-ignore-revs-file", "--incremental", commit, "--", path], cancellationToken))
        {
            yield return chunk;
        }
    }

    private static IAsyncEnumerable<BlameChunk> ReadAsync(RepositoryContext repository, IReadOnlyList<string> arguments, CancellationToken cancellationToken) =>
        GitOutputReader.ReadAsync<BlameChunk>(repository.Runner, repository.Request(["blame", .. arguments]), ReadChunksAsync, cancellationToken);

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

    /// <summary>Stable in the C locale. The commit and the path were found before, so nothing else has these reasons.</summary>
    [GeneratedRegex("^fatal: (?:invalid object name|could not open object name list): ", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex UnreadableList();
}
