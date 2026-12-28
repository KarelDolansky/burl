using System.Globalization;
using System.Text;
using Burl.Core.Repositories;
using Burl.Core.Writing;

namespace Burl.Core.Repair;

/// <summary>Reads what the directories of commits have in them: each one once, and many with one command.</summary>
/// <param name="repository">The repository.</param>
/// <param name="isDamaged">Whether the file of an object is damaged.</param>
/// <param name="idLength">The number of characters of an id.</param>
/// <param name="cancellationToken">Cancels the reading.</param>
internal sealed class StoredDirectories(RepositoryContext repository, Func<string, bool> isDamaged, int idLength, CancellationToken cancellationToken)
{
    private static readonly IReadOnlySet<int> AnyExitCode = new HashSet<int> { 0, 128 };

    private readonly Dictionary<string, List<TreeItem>?> _read = new(StringComparer.Ordinal);

    /// <summary>What a directory that was read has in it; <see langword="null"/> when git cannot read it.</summary>
    public IReadOnlyList<TreeItem>? this[string id] => _read[id];

    public async Task ReadAsync(IEnumerable<string> ids)
    {
        var waiting = ids.Distinct(StringComparer.Ordinal).Where(id => !_read.ContainsKey(id)).OrderBy(isDamaged).ToList();
        while (waiting.Count > 0)
        {
            using var input = new MemoryStream(Encoding.ASCII.GetBytes(string.Concat(waiting.Select(id => id + '\n'))));
            var output = await repository.Runner.RunAsync(repository.Request("cat-file", "--batch") with { StandardInput = input, SuccessExitCodes = AnyExitCode }, cancellationToken);
            var count = Parse(waiting, output.StandardOutput);

            // git stops at an object that it cannot read.
            if (count < waiting.Count)
            {
                _read.Add(waiting[count], null);
                count++;
            }

            waiting.RemoveRange(0, count);
        }
    }

    /// <summary>Reads for each id: id SP type SP size LF content LF, or id SP <c>missing</c> LF.</summary>
    /// <returns>How many of the ids have a whole answer.</returns>
    private int Parse(List<string> ids, ReadOnlyMemory<byte> output)
    {
        var left = output.Span;
        for (var i = 0; i < ids.Count; i++)
        {
            var end = left.IndexOf((byte)'\n');
            if (end < 0)
            {
                return i;
            }

            var fields = Encoding.ASCII.GetString(left[..end]).Split(' ');
            left = left[(end + 1)..];
            if (fields.Length < 3)
            {
                _read.Add(ids[i], null);
                continue;
            }

            var size = int.Parse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture);
            if (left.Length <= size)
            {
                return i;
            }

            var content = left[..size];
            var isRight = fields[1] == IndexTrees.Type && (!isDamaged(ids[i]) || FileObjectId.Of(IndexTrees.Type, content, idLength) == ids[i]);
            _read.Add(ids[i], isRight ? TreeItem.ParseContent(content, idLength) : null);
            left = left[(size + 1)..];
        }

        return ids.Count;
    }
}
