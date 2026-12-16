using Microsoft.Extensions.Options;

namespace Burl.Core.Git;

/// <summary>
/// Least-recently-used cache of blob contents keyed by object id, bounded by total bytes. Object ids name immutable
/// content, so entries never need invalidation and one cache serves every open repository.
/// </summary>
public sealed class GitObjectCache(IOptions<GitOptions> options)
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _entries = new(StringComparer.Ordinal);
    private readonly LinkedList<Entry> _recency = new();
    private long _bytes;

    private long Capacity => options.Value.ObjectCacheBytes;

    public long Bytes
    {
        get
        {
            lock (_lock)
            {
                return _bytes;
            }
        }
    }

    public bool TryGet(string objectId, out ReadOnlyMemory<byte> content)
    {
        lock (_lock)
        {
            if (_entries.TryGetValue(objectId, out var node))
            {
                _recency.Remove(node);
                _recency.AddFirst(node);
                content = node.Value.Content;
                return true;
            }
        }

        content = default;
        return false;
    }

    /// <summary>Stores the content unless it alone exceeds the capacity; evicts the least recently used entries.</summary>
    public void Add(string objectId, ReadOnlyMemory<byte> content)
    {
        if (content.Length > Capacity)
        {
            return;
        }

        lock (_lock)
        {
            if (_entries.ContainsKey(objectId))
            {
                return;
            }

            _entries[objectId] = _recency.AddFirst(new Entry(objectId, content));
            _bytes += content.Length;

            while (_bytes > Capacity && _recency.Last is { } oldest)
            {
                _recency.RemoveLast();
                _entries.Remove(oldest.Value.ObjectId);
                _bytes -= oldest.Value.Content.Length;
            }
        }
    }

    private sealed record Entry(string ObjectId, ReadOnlyMemory<byte> Content);
}
