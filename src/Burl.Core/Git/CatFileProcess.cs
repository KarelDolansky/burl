using System.Globalization;
using System.Text;
using System.Threading.Channels;
using Burl.Core.Parsing;

namespace Burl.Core.Git;

/// <summary>
/// One long-lived <c>git cat-file --batch</c> or <c>--batch-check</c> process, run through <see cref="IGitRunner"/> so
/// the read-only policy and environment apply. Not thread-safe: the owner serialises requests. After any failure the
/// position in the output is unknown and the process must be disposed.
/// </summary>
internal sealed class CatFileProcess : IAsyncDisposable
{
    private readonly Channel<ReadOnlyMemory<byte>> _input = Channel.CreateUnbounded<ReadOnlyMemory<byte>>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

    private readonly TaskCompletionSource<Stream> _output = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task<GitResult> _run;
    private BufferedResponseReader? _reader;

    public CatFileProcess(IGitRunner runner, string repositoryPath, bool withContent)
    {
        var request = new GitRequest(repositoryPath, "cat-file", withContent ? "--batch" : "--batch-check")
        {
            StandardInput = new ChannelReadStream(_input.Reader),
            Timeout = Timeout.InfiniteTimeSpan,
        };

        _run = runner.RunStreamingAsync(request, HoldOutputAsync, _stop.Token);
    }

    /// <summary>Sends one object name and reads the header of the answer.</summary>
    /// <returns>The object, or <see langword="null"/> when it does not exist.</returns>
    /// <exception cref="GitException">git exited; the exception says why (for example not a repository).</exception>
    public async Task<GitObjectInfo?> RequestAsync(string objectName, CancellationToken cancellationToken)
    {
        var reader = await GetReaderAsync(cancellationToken);
        _input.Writer.TryWrite(Encoding.UTF8.GetBytes(objectName + "\n"));
        try
        {
            return ParseHeader(await reader.ReadLineAsync(cancellationToken), objectName);
        }
        catch (EndOfStreamException ex)
        {
            throw await ExitReasonAsync(ex);
        }
    }

    /// <summary>Reads the content that follows a <c>--batch</c> header, and its trailing LF.</summary>
    public async Task<byte[]> ReadContentAsync(GitObjectInfo info, CancellationToken cancellationToken)
    {
        var content = new byte[info.Size];
        try
        {
            await _reader!.ReadExactlyAsync(content, cancellationToken);
            await _reader.SkipAsync(1, cancellationToken);
        }
        catch (EndOfStreamException ex)
        {
            throw await ExitReasonAsync(ex);
        }

        return content;
    }

    /// <summary>Skips the content that follows a <c>--batch</c> header, and its trailing LF.</summary>
    public async Task SkipContentAsync(GitObjectInfo info, CancellationToken cancellationToken)
    {
        try
        {
            await _reader!.SkipAsync(info.Size + 1, cancellationToken);
        }
        catch (EndOfStreamException ex)
        {
            throw await ExitReasonAsync(ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        // Closing stdin ends git normally; stopping kills it if it does not exit by itself.
        _input.Writer.TryComplete();
        _closed.TrySetResult();
        try
        {
            await _run.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (TimeoutException)
        {
            await _stop.CancelAsync();
        }
        catch (Exception ex) when (ex is GitException or OperationCanceledException or IOException)
        {
            // The process already failed; the request that saw the failure reported it.
        }

        try
        {
            await _run;
        }
        catch (Exception ex) when (ex is GitException or OperationCanceledException or IOException)
        {
            // As above: disposal only waits for the process to end.
        }

        _stop.Dispose();
    }

    /// <summary>git closed its output: let it finish and return its own error (exit code and stderr) if it has one.</summary>
    private async Task<Exception> ExitReasonAsync(EndOfStreamException endOfOutput)
    {
        _input.Writer.TryComplete();
        _closed.TrySetResult();
        try
        {
            await _run.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (GitException ex)
        {
            return ex;
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException or IOException)
        {
            // No better reason than the closed output.
        }

        return new GitException("git cat-file exited unexpectedly.", endOfOutput);
    }

    private async Task HoldOutputAsync(Stream stdout, CancellationToken cancellationToken)
    {
        _output.TrySetResult(stdout);
        await _closed.Task.WaitAsync(cancellationToken);
    }

    private async Task<BufferedResponseReader> GetReaderAsync(CancellationToken cancellationToken)
    {
        if (_reader is not null)
        {
            return _reader;
        }

        var first = await Task.WhenAny(_output.Task, _run).WaitAsync(cancellationToken);
        if (first == _run)
        {
            await _run;
            throw new GitOutputException("git cat-file exited before reading any request.");
        }

        return _reader = new BufferedResponseReader(await _output.Task);
    }

    private static GitObjectInfo? ParseHeader(string header, string objectName)
    {
        if (header == objectName + " missing")
        {
            return null;
        }

        if (header == objectName + " ambiguous")
        {
            throw new GitOutputException($"The object name '{objectName}' is ambiguous.");
        }

        var fields = header.Split(' ');
        if (fields.Length != 3 || !long.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out var size))
        {
            throw new GitOutputException($"git cat-file printed an unexpected header '{header}' for '{objectName}'.");
        }

        return new GitObjectInfo(fields[0], fields[1], size);
    }
}
