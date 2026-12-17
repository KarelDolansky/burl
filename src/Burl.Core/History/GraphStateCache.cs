namespace Burl.Core.History;

/// <summary>
/// The graph state at page boundaries, so the next page of a history continues the graph without laying out the
/// pages before it again. Least recently used entries are dropped beyond <see cref="Capacity"/>. Thread-safe.
/// </summary>
public sealed class GraphStateCache
{
    public const int Capacity = 256;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, GraphState State)>> _entries = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Key, GraphState State)> _order = new();

    public GraphState? Get(string key)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var node))
            {
                return null;
            }

            _order.Remove(node);
            _order.AddFirst(node);
            return node.Value.State;
        }
    }

    public void Set(string key, GraphState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var existing))
            {
                _order.Remove(existing);
            }

            _entries[key] = _order.AddFirst((key, state));
            while (_entries.Count > Capacity)
            {
                var last = _order.Last!;
                _order.RemoveLast();
                _entries.Remove(last.Value.Key);
            }
        }
    }
}
