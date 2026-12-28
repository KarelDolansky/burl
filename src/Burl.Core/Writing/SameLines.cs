namespace Burl.Core.Writing;

/// <summary>Compares contents without the carriage returns before line feeds, which git may add or remove too.</summary>
internal static class SameLines
{
    private const byte CarriageReturn = (byte)'\r';
    private const byte LineFeed = (byte)'\n';

    /// <summary>Reads both until they differ, of any size.</summary>
    public static async Task<bool> AreInAsync(Stream one, Stream other, CancellationToken cancellationToken)
    {
        var (first, second) = (new Lines(one), new Lines(other));
        while (true)
        {
            var left = await first.PeekAsync(cancellationToken);
            var right = await second.PeekAsync(cancellationToken);
            var length = Math.Min(left.Length, right.Length);
            if (length == 0)
            {
                return left.Length == right.Length;
            }

            if (!left.Span[..length].SequenceEqual(right.Span[..length]))
            {
                return false;
            }

            first.Skip(length);
            second.Skip(length);
        }
    }

    /// <summary>A content without the carriage returns before line feeds.</summary>
    private sealed class Lines(Stream stream)
    {
        private readonly byte[] _buffer = new byte[81920];
        private int _start;
        private int _end;

        /// <summary>The last block ended with a carriage return, and what follows it is not known yet.</summary>
        private bool _endsWithReturn;

        /// <returns>What comes next; empty at the end.</returns>
        public async ValueTask<ReadOnlyMemory<byte>> PeekAsync(CancellationToken cancellationToken)
        {
            while (_start == _end && await FillAsync(cancellationToken))
            {
            }

            return _buffer.AsMemory(_start, _end - _start);
        }

        public void Skip(int count) => _start += count;

        /// <returns>Whether there may be more.</returns>
        private async Task<bool> FillAsync(CancellationToken cancellationToken)
        {
            var kept = 0;
            if (_endsWithReturn)
            {
                _buffer[kept++] = CarriageReturn;
            }

            var read = await stream.ReadAsync(_buffer.AsMemory(kept), cancellationToken);
            _start = 0;
            _endsWithReturn = false;
            _end = read == 0 ? kept : WithoutReturns(kept + read);
            return read > 0;
        }

        /// <returns>The number of bytes that are left.</returns>
        private int WithoutReturns(int length)
        {
            var count = 0;
            for (var i = 0; i < length; i++)
            {
                if (_buffer[i] == CarriageReturn && i == length - 1)
                {
                    _endsWithReturn = true;
                }
                else if (_buffer[i] != CarriageReturn || _buffer[i + 1] != LineFeed)
                {
                    _buffer[count++] = _buffer[i];
                }
            }

            return count;
        }
    }
}
