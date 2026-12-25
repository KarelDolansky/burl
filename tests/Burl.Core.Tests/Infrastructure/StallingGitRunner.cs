using Burl.Core.Git;

namespace Burl.Core.Tests.Infrastructure;

/// <summary>
/// Wraps the real runner; the output of a streamed command and of an interactive session gives no more than
/// <paramref name="stallAfter"/> bytes, so a larger answer never ends and git waits for its reader.
/// </summary>
internal sealed class StallingGitRunner(IGitRunner inner, long stallAfter) : IGitRunner
{
    public Task<GitResult> RunAsync(GitRequest request, CancellationToken cancellationToken) => inner.RunAsync(request, cancellationToken);

    public Task<GitResult> RunStreamingAsync(GitRequest request, Func<Stream, CancellationToken, Task> readOutput, CancellationToken cancellationToken) =>
        inner.RunStreamingAsync(request, (output, token) => readOutput(new StallingStream(output, stallAfter), token), cancellationToken);

    public Task<GitResult> RunInteractiveAsync(GitRequest request, Func<Stream, Stream, CancellationToken, Task> session, CancellationToken cancellationToken) =>
        inner.RunInteractiveAsync(request, (input, output, token) => session(input, new StallingStream(output, stallAfter), token), cancellationToken);

    private sealed class StallingStream(Stream inner, long remaining) : Stream
    {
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
            if (remaining <= 0)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            var read = await inner.ReadAsync(buffer[..(int)Math.Min(buffer.Length, remaining)], cancellationToken);
            remaining -= read;
            return read;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
