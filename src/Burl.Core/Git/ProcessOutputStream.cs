namespace Burl.Core.Git;

/// <summary>
/// An output stream of a process that ends soon after the process has. A program that a hook left in the background
/// keeps the pipe open as long as it runs; what it still writes is read and dropped, because a closed pipe would end it.
/// </summary>
internal sealed class ProcessOutputStream(Stream pipe, Task exited) : Stream
{
    /// <summary>Everything the process wrote is in the pipe once it has exited; this is the time to read it.</summary>
    private static readonly TimeSpan ReadingTime = TimeSpan.FromMilliseconds(500);

    private readonly Task _end = EndAsync(exited);
    private readonly byte[] _buffer = new byte[16 * 1024];
    private int _offset;
    private int _count;
    private bool _ended;
    private bool _dropping;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_count == 0 && !_ended)
        {
            await FillAsync(cancellationToken);
        }

        var copied = Math.Min(_count, buffer.Length);
        _buffer.AsMemory(_offset, copied).CopyTo(buffer);
        _offset += copied;
        _count -= copied;
        return copied;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override void Flush() => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_dropping)
        {
            pipe.Dispose();
        }

        base.Dispose(disposing);
    }

    private static async Task EndAsync(Task exited)
    {
        await exited;
        await Task.Delay(ReadingTime);
    }

    private async Task FillAsync(CancellationToken cancellationToken)
    {
        var read = pipe.ReadAsync(_buffer, CancellationToken.None).AsTask();
        try
        {
            await Task.WhenAny(read, _end).WaitAsync(cancellationToken);
        }
        finally
        {
            if (!read.IsCompleted)
            {
                _ended = true;
                _dropping = true;
                _ = DropRestAsync(read);
            }
        }

        if (!_ended)
        {
            _offset = 0;
            _count = await read;
            _ended = _count == 0;
        }
    }

    private async Task DropRestAsync(Task<int> read)
    {
        await using (pipe)
        {
            try
            {
                while (await read > 0)
                {
                    read = pipe.ReadAsync(_buffer, CancellationToken.None).AsTask();
                }
            }
            catch (IOException)
            {
                // The other end is gone.
            }
        }
    }
}
