using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;

namespace Burl.Core.Repositories;

/// <summary>Path lists from <c>git ls-files</c>: tracked files for quick-open, the contents of untracked directories.</summary>
public static class FileListService
{
    /// <summary>Tracked paths in index order, read while git is still listing them. A conflicted path is listed once.</summary>
    /// <exception cref="ArgumentException">The repository is bare.</exception>
    public static IAsyncEnumerable<string> ListTrackedAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        RequireWorkingTree(repository);
        return ReadTrackedAsync(repository, cancellationToken);
    }

    private static async IAsyncEnumerable<string> ReadTrackedAsync(
        RepositoryContext repository,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var paths = Channel.CreateBounded<string>(new BoundedChannelOptions(1024) { SingleReader = true, SingleWriter = true });
        var producer = ProduceAsync(repository, paths.Writer, stop.Token);
        try
        {
            await foreach (var path in paths.Reader.ReadAllAsync(cancellationToken))
            {
                yield return path;
            }
        }
        finally
        {
            await stop.CancelAsync();
            await producer;
        }
    }

    /// <summary>Untracked, not ignored files below <paramref name="directory"/>, recursively.</summary>
    /// <exception cref="ArgumentException">The repository is bare.</exception>
    /// <exception cref="InvalidRepositoryPathException">The directory is not allowed.</exception>
    public static async Task<IReadOnlyList<string>> ListUntrackedAsync(RepositoryContext repository, string directory, CancellationToken cancellationToken)
    {
        RequireWorkingTree(repository);
        directory = RepositoryPath.Validate(directory.TrimEnd('/', '\\'));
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

    private static async Task ProduceAsync(RepositoryContext repository, ChannelWriter<string> writer, CancellationToken cancellationToken)
    {
        try
        {
            await repository.Runner.RunStreamingAsync(
                repository.Request("ls-files", "-z"),
                (output, ct) => ReadPathsAsync(output, writer, ct),
                cancellationToken);
            writer.Complete();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            writer.TryComplete();
        }
        catch (Exception ex)
        {
            writer.TryComplete(ex);
        }
    }

    private static async Task ReadPathsAsync(Stream output, ChannelWriter<string> writer, CancellationToken cancellationToken)
    {
        var pending = new ArrayBufferWriter<byte>();
        var chunk = new byte[64 * 1024];
        var paths = new List<string>();
        string? previous = null;
        int read;
        while ((read = await output.ReadAsync(chunk, cancellationToken)) > 0)
        {
            SplitPaths(chunk.AsSpan(0, read), pending, paths);
            foreach (var path in paths)
            {
                if (path != previous)
                {
                    await writer.WriteAsync(path, cancellationToken);
                    previous = path;
                }
            }

            paths.Clear();
        }

        if (pending.WrittenCount > 0)
        {
            throw new Parsing.GitOutputException("git ls-files output does not end with NUL.");
        }
    }

    /// <summary>Completes the NUL-terminated paths in <paramref name="chunk"/>; an unfinished path stays in <paramref name="pending"/>.</summary>
    private static void SplitPaths(ReadOnlySpan<byte> chunk, ArrayBufferWriter<byte> pending, List<string> paths)
    {
        int end;
        while ((end = chunk.IndexOf((byte)0)) >= 0)
        {
            pending.Write(chunk[..end]);
            paths.Add(Encoding.UTF8.GetString(pending.WrittenSpan));
            pending.ResetWrittenCount();
            chunk = chunk[(end + 1)..];
        }

        pending.Write(chunk);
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
