using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace Burl.Core.Git;

/// <summary>Items parsed from a git command's output while git is still writing it (large listings, blame).</summary>
public static class GitOutputReader
{
    private const int Capacity = 1024;

    /// <summary>
    /// Runs <paramref name="request"/> and yields what <paramref name="parse"/> writes, in order. Stopping the
    /// enumeration stops git. A git or parse failure is thrown from the enumeration.
    /// </summary>
    /// <param name="runner">Runs git.</param>
    /// <param name="request">The command.</param>
    /// <param name="parse">Reads standard output to its end and writes the parsed items.</param>
    /// <param name="cancellationToken">Stops git and the enumeration.</param>
    public static IAsyncEnumerable<T> ReadAsync<T>(
        IGitRunner runner,
        GitRequest request,
        Func<Stream, ChannelWriter<T>, CancellationToken, Task> parse,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(parse);
        return ReadItemsAsync(runner, request, parse, cancellationToken);
    }

    private static async IAsyncEnumerable<T> ReadItemsAsync<T>(
        IGitRunner runner,
        GitRequest request,
        Func<Stream, ChannelWriter<T>, CancellationToken, Task> parse,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var items = Channel.CreateBounded<T>(new BoundedChannelOptions(Capacity) { SingleReader = true, SingleWriter = true });
        var producer = ProduceAsync(runner, request, parse, items.Writer, stop.Token);
        try
        {
            await foreach (var item in items.Reader.ReadAllAsync(cancellationToken))
            {
                yield return item;
            }
        }
        finally
        {
            await stop.CancelAsync();
            await producer;
        }
    }

    private static async Task ProduceAsync<T>(
        IGitRunner runner,
        GitRequest request,
        Func<Stream, ChannelWriter<T>, CancellationToken, Task> parse,
        ChannelWriter<T> writer,
        CancellationToken cancellationToken)
    {
        try
        {
            await runner.RunStreamingAsync(request, (output, ct) => parse(output, writer, ct), cancellationToken);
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
}
