using System.Text;

namespace Burl.Core.Git;

/// <summary>Reads lines and exact byte counts from a stream without reading past what it returns.</summary>
internal sealed class BufferedResponseReader(Stream stream)
{
    private readonly byte[] _buffer = new byte[64 * 1024];
    private int _start;
    private int _end;

    /// <summary>Reads up to the next LF and returns the line without it.</summary>
    /// <exception cref="EndOfStreamException">The stream ended first.</exception>
    public async ValueTask<string> ReadLineAsync(CancellationToken cancellationToken)
    {
        var (line, complete) = await ReadToNewlineAsync(cancellationToken);
        return complete ? line! : throw new EndOfStreamException("git closed its output.");
    }

    /// <summary>
    /// Reads up to the next LF and returns the line without it; at the end of the stream, the last line without an LF,
    /// or <see langword="null"/> when nothing is left.
    /// </summary>
    public async ValueTask<string?> ReadLineOrEndAsync(CancellationToken cancellationToken) =>
        (await ReadToNewlineAsync(cancellationToken)).Line;

    /// <summary>The bytes up to the next LF (complete) or to the end of the stream (null when there were none).</summary>
    private async ValueTask<(string? Line, bool Complete)> ReadToNewlineAsync(CancellationToken cancellationToken)
    {
        var line = new MemoryStream();
        while (true)
        {
            if (_start == _end && !await TryFillAsync(cancellationToken))
            {
                return (line.Length == 0 ? null : Decode(line), false);
            }

            var available = _buffer.AsSpan(_start, _end - _start);
            var newline = available.IndexOf((byte)'\n');
            if (newline >= 0)
            {
                line.Write(available[..newline]);
                _start += newline + 1;
                return (Decode(line), true);
            }

            line.Write(available);
            _start = _end;
        }
    }

    private static string Decode(MemoryStream line) => Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length);

    /// <exception cref="EndOfStreamException">The stream ended first.</exception>
    public async ValueTask ReadExactlyAsync(Memory<byte> destination, CancellationToken cancellationToken)
    {
        while (!destination.IsEmpty)
        {
            if (_start == _end)
            {
                await FillAsync(cancellationToken);
            }

            var count = Math.Min(destination.Length, _end - _start);
            _buffer.AsMemory(_start, count).CopyTo(destination);
            _start += count;
            destination = destination[count..];
        }
    }

    /// <exception cref="EndOfStreamException">The stream ended first.</exception>
    public async ValueTask SkipAsync(long count, CancellationToken cancellationToken)
    {
        while (count > 0)
        {
            if (_start == _end)
            {
                await FillAsync(cancellationToken);
            }

            var skipped = (int)Math.Min(count, _end - _start);
            _start += skipped;
            count -= skipped;
        }
    }

    private async ValueTask FillAsync(CancellationToken cancellationToken)
    {
        if (!await TryFillAsync(cancellationToken))
        {
            throw new EndOfStreamException("git closed its output.");
        }
    }

    private async ValueTask<bool> TryFillAsync(CancellationToken cancellationToken)
    {
        _start = 0;
        _end = await stream.ReadAsync(_buffer, cancellationToken);
        return _end > 0;
    }
}
