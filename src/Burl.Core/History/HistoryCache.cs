namespace Burl.Core.History;

/// <summary>
/// What the history keeps between pages of the same history: the graph state at page boundaries, so the next page
/// continues the graph without laying out the pages before it again, and the commits read ahead of a page, so the
/// next page does not start <c>git log</c> again. Keys name a history and a position in it. Each store drops its
/// least recently used entries beyond <see cref="Capacity"/>. Thread-safe.
/// </summary>
public sealed class HistoryCache
{
    public const int Capacity = 256;

    private readonly LruStore<GraphState> _graphs = new(Capacity);
    private readonly LruStore<CommitsAhead> _commits = new(Capacity);

    public GraphState? GetGraph(string key) => _graphs.Get(key);

    public void SetGraph(string key, GraphState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _graphs.Set(key, state);
    }

    public CommitsAhead? GetCommits(string key) => _commits.Get(key);

    public void SetCommits(string key, CommitsAhead commits)
    {
        ArgumentNullException.ThrowIfNull(commits);
        _commits.Set(key, commits);
    }

    private sealed class LruStore<TValue>(int capacity)
        where TValue : class
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<string, LinkedListNode<(string Key, TValue Value)>> _entries = new(StringComparer.Ordinal);
        private readonly LinkedList<(string Key, TValue Value)> _order = new();

        public TValue? Get(string key)
        {
            lock (_gate)
            {
                if (!_entries.TryGetValue(key, out var node))
                {
                    return null;
                }

                _order.Remove(node);
                _order.AddFirst(node);
                return node.Value.Value;
            }
        }

        public void Set(string key, TValue value)
        {
            lock (_gate)
            {
                if (_entries.TryGetValue(key, out var existing))
                {
                    _order.Remove(existing);
                }

                _entries[key] = _order.AddFirst((key, value));
                while (_entries.Count > capacity)
                {
                    var last = _order.Last!;
                    _order.RemoveLast();
                    _entries.Remove(last.Value.Key);
                }
            }
        }
    }
}

/// <summary>Commits of a history from a position on, in <c>git log</c> order.</summary>
/// <param name="Commits">The commits read.</param>
/// <param name="ReachesEnd">Whether the commits run to the end of the history.</param>
public sealed record CommitsAhead(IReadOnlyList<CommitSummary> Commits, bool ReachesEnd);
