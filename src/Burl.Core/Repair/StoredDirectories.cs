using Burl.Core.Writing;

namespace Burl.Core.Repair;

/// <summary>Reads what the directories of commits have in them, each one once.</summary>
/// <param name="objects">Reads the objects.</param>
/// <param name="isDamaged">Whether the file of an object is damaged.</param>
/// <param name="idLength">The number of characters of an id.</param>
/// <param name="cancellationToken">Cancels the reading.</param>
internal sealed class StoredDirectories(ObjectBatch objects, Func<string, bool> isDamaged, int idLength, CancellationToken cancellationToken)
{
    private readonly Dictionary<string, List<TreeItem>?> _read = new(StringComparer.Ordinal);

    /// <summary>What a directory that was read has in it; <see langword="null"/> when git cannot read it.</summary>
    public IReadOnlyList<TreeItem>? this[string id] => _read[id];

    public async Task ReadAsync(IEnumerable<string> ids)
    {
        var waiting = ids.Distinct(StringComparer.Ordinal).Where(id => !_read.ContainsKey(id)).OrderBy(isDamaged).ToList();
        await objects.ReadAsync(waiting, async (id, type, size, reader) =>
        {
            var content = new byte[size];
            await reader.ReadExactlyAsync(content, cancellationToken);

            // git does not compare the content of a damaged file with its id.
            var isRight = type == IndexTrees.Type && (!isDamaged(id) || FileObjectId.Of(type, content, idLength) == id);
            _read[id] = isRight ? TreeItem.ParseContent(content, idLength) : null;
        });
        foreach (var id in waiting)
        {
            _read.TryAdd(id, null);
        }
    }
}
