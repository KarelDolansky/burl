using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;

namespace Burl.Core.Parsing;

/// <summary>The fields of git's <c>-z</c> output, read while git writes it.</summary>
public static class NulFieldReader
{
    /// <exception cref="GitOutputException">The output does not end with NUL.</exception>
    public static async IAsyncEnumerable<string> ReadAsync(Stream output, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(output);
        var pending = new ArrayBufferWriter<byte>();
        var fields = new List<string>();
        var chunk = new byte[64 * 1024];
        int read;
        while ((read = await output.ReadAsync(chunk, cancellationToken)) > 0)
        {
            Split(chunk.AsSpan(0, read), pending, fields);
            foreach (var field in fields)
            {
                yield return field;
            }

            fields.Clear();
        }

        if (pending.WrittenCount > 0)
        {
            throw new GitOutputException("git output is not NUL-terminated.");
        }
    }

    /// <summary>Completes the fields that end in <paramref name="chunk"/>; an unfinished one stays in <paramref name="pending"/>.</summary>
    private static void Split(ReadOnlySpan<byte> chunk, ArrayBufferWriter<byte> pending, List<string> fields)
    {
        int end;
        while ((end = chunk.IndexOf((byte)0)) >= 0)
        {
            pending.Write(chunk[..end]);
            fields.Add(Encoding.UTF8.GetString(pending.WrittenSpan));
            pending.ResetWrittenCount();
            chunk = chunk[(end + 1)..];
        }

        pending.Write(chunk);
    }
}
