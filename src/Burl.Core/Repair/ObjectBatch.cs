using System.Globalization;
using System.Text;
using Burl.Core.Git;
using Burl.Core.Repositories;
using Burl.Core.Writing;

namespace Burl.Core.Repair;

/// <summary>Reads many objects with one command. git ends at one that it cannot read, so another command reads the ones after it.</summary>
/// <param name="repository">The repository.</param>
/// <param name="cancellationToken">Cancels the reading.</param>
internal sealed class ObjectBatch(RepositoryContext repository, CancellationToken cancellationToken)
{
    private const int BufferSize = 64 * 1024;

    private static readonly IReadOnlySet<int> AnyExitCode = new HashSet<int> { 0, 128 };

    /// <param name="ids">The ids; those that git may not be able to read are best the last ones.</param>
    /// <param name="readAsync">Gets the id, the type and the size of each object that git has, and reads its content to the end.</param>
    public async Task ReadAsync(IReadOnlyList<string> ids, Func<string, string, long, BufferedResponseReader, Task> readAsync)
    {
        for (var start = 0; start < ids.Count; start++)
        {
            start += await ReadFirstAsync([.. ids.Skip(start)], readAsync);
        }
    }

    /// <summary>The objects that git can read and whose contents have the checksums that are their ids.</summary>
    public async Task<HashSet<string>> FindWholeAsync(IReadOnlyList<string> ids)
    {
        var whole = new HashSet<string>(StringComparer.Ordinal);
        var buffer = new byte[BufferSize];
        await ReadAsync(ids, async (id, type, size, content) =>
        {
            using var hash = FileObjectId.Create(type, id.Length, size);
            for (var left = size; left > 0;)
            {
                var part = buffer.AsMemory(0, (int)Math.Min(left, buffer.Length));
                await content.ReadExactlyAsync(part, cancellationToken);
                hash.AppendData(part.Span);
                left -= part.Length;
            }

            if (Convert.ToHexStringLower(hash.GetHashAndReset()) == id)
            {
                whole.Add(id);
            }
        });
        return whole;
    }

    /// <returns>How many of the objects git has given an answer for.</returns>
    private async Task<int> ReadFirstAsync(List<string> ids, Func<string, string, long, BufferedResponseReader, Task> readAsync)
    {
        var count = 0;
        using var input = new MemoryStream(Encoding.ASCII.GetBytes(string.Concat(ids.Select(id => id + '\n'))));
        await repository.Runner.RunStreamingAsync(
            repository.Request("cat-file", "--batch") with { StandardInput = input, SuccessExitCodes = AnyExitCode },
            async (output, token) =>
            {
                var reader = new BufferedResponseReader(output);
                try
                {
                    foreach (var id in ids)
                    {
                        // <id> SP <type> SP <size> LF <content> LF, or <id> SP missing LF.
                        if ((await reader.ReadLineAsync(token)).Split(' ') is [_, var type, var size])
                        {
                            await readAsync(id, type, long.Parse(size, NumberStyles.None, CultureInfo.InvariantCulture), reader);
                            await reader.SkipAsync(1, token);
                        }

                        count++;
                    }
                }
                catch (EndOfStreamException)
                {
                    // git has ended at the object after the counted ones.
                }
            },
            cancellationToken);
        return count;
    }
}
