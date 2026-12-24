namespace Burl.Core.History;

/// <summary>How a line of the graph crosses one row.</summary>
public enum GraphLineKind
{
    /// <summary>Passes the row from lane <see cref="GraphLine.From"/> at the top to lane <see cref="GraphLine.To"/> at the bottom.</summary>
    Through,

    /// <summary>Comes from lane <see cref="GraphLine.From"/> at the top into the row's commit (a child above).</summary>
    IntoCommit,

    /// <summary>Leaves the row's commit for lane <see cref="GraphLine.To"/> at the bottom (towards a parent).</summary>
    FromCommit,
}

/// <summary>One line segment of a row. Lanes are columns counted from 0 at the left.</summary>
/// <param name="Kind">How the line crosses the row.</param>
/// <param name="From">Lane at the top of the row; the commit's lane for <see cref="GraphLineKind.FromCommit"/>.</param>
/// <param name="To">Lane at the bottom of the row; the commit's lane for <see cref="GraphLineKind.IntoCommit"/>.</param>
public sealed record GraphLine(GraphLineKind Kind, int From, int To);

/// <summary>The graph of one history row: the commit's lane and the lines that cross the row.</summary>
/// <param name="Lane">Lane of the commit's node.</param>
/// <param name="Lines">Line segments: those from the row above in lane order, then those to the parents.</param>
public sealed record GraphRow(int Lane, IReadOnlyList<GraphLine> Lines)
{
    /// <summary>The row for a graph that draws only the first <paramref name="lanes"/> lanes: without the lines beyond them.</summary>
    public GraphRow Within(int lanes) =>
        Lines.All(line => IsWithin(line, lanes)) ? this : this with { Lines = [.. Lines.Where(line => IsWithin(line, lanes))] };

    private static bool IsWithin(GraphLine line, int lanes) => Math.Min(line.From, line.To) < lanes;
}

/// <summary>
/// The lanes between two rows: for each lane, the commit it leads to, or <see langword="null"/> when it is free.
/// Immutable, so it can be kept between pages.
/// </summary>
public sealed class GraphState
{
    private readonly string?[] _lanes;

    private GraphState(string?[] lanes) => _lanes = lanes;

    public static GraphState Empty { get; } = new([]);

    public IReadOnlyList<string?> Lanes => _lanes;

    internal static GraphState From(List<string?> lanes)
    {
        var count = lanes.Count;
        while (count > 0 && lanes[count - 1] is null)
        {
            count--;
        }

        return new GraphState([.. lanes.Take(count)]);
    }
}

/// <summary>
/// Assigns the commits of a topologically ordered history to lanes and describes the lines between them (plan 4.4).
/// Lanes keep their column while they are in use; a freed lane is reused by the next new line. Incremental: the state
/// after one page continues the graph on the next.
/// </summary>
public static class GraphLayout
{
    /// <summary>Lays out <paramref name="commits"/>, which follow the commits that produced <paramref name="state"/>.</summary>
    /// <returns>One row per commit and the state after the last one.</returns>
    public static (IReadOnlyList<GraphRow> Rows, GraphState State) Continue(GraphState state, IReadOnlyList<CommitSummary> commits)
    {
        ArgumentNullException.ThrowIfNull(commits);
        return Continue(state, commits.Select(c => (c.Id, c.Parents)));
    }

    /// <summary>Lays out commits given as their id and parent ids.</summary>
    public static (IReadOnlyList<GraphRow> Rows, GraphState State) Continue(
        GraphState state,
        IEnumerable<(string Id, IReadOnlyList<string> Parents)> commits)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(commits);
        var lanes = new List<string?>(state.Lanes);
        var rows = new List<GraphRow>();
        foreach (var (id, parents) in commits)
        {
            rows.Add(Place(lanes, id, parents, withRow: true)!);
        }

        return (rows, GraphState.From(lanes));
    }

    /// <summary>The state after <paramref name="commits"/>, without their rows: the same lanes as <see cref="Continue(GraphState, IEnumerable{ValueTuple{string, IReadOnlyList{string}}})"/>.</summary>
    public static GraphState Advance(GraphState state, IEnumerable<(string Id, IReadOnlyList<string> Parents)> commits)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(commits);
        var lanes = new List<string?>(state.Lanes);
        foreach (var (id, parents) in commits)
        {
            Place(lanes, id, parents, withRow: false);
        }

        return GraphState.From(lanes);
    }

    private static GraphRow? Place(List<string?> lanes, string id, IReadOnlyList<string> parents, bool withRow)
    {
        var above = withRow ? lanes.ToArray() : null;
        var lane = lanes.IndexOf(id);
        if (lane < 0)
        {
            lane = FreeLane(lanes, from: 0);
        }

        for (var i = 0; i < lanes.Count; i++)
        {
            if (lanes[i] == id)
            {
                lanes[i] = null;
            }
        }

        var moved = withRow ? new Dictionary<int, int>() : null;
        var parentLanes = withRow ? new List<int>(parents.Count) : null;
        for (var p = 0; p < parents.Count; p++)
        {
            var parent = parents[p];
            var existing = lanes.IndexOf(parent);
            if (p == 0 && (existing < 0 || existing > lane))
            {
                // The first parent continues in the commit's lane; a line already heading for it further right moves
                // over, so a line of history keeps to the left.
                if (existing >= 0)
                {
                    lanes[existing] = null;
                    moved?.Add(existing, lane);
                }

                lanes[lane] = parent;
                parentLanes?.Add(lane);
            }
            else if (existing >= 0)
            {
                parentLanes?.Add(existing);
            }
            else
            {
                var free = FreeLane(lanes, from: lane + 1);
                lanes[free] = parent;
                parentLanes?.Add(free);
            }
        }

        if (above is null || parentLanes is null || moved is null)
        {
            return null;
        }

        var lines = new List<GraphLine>();
        for (var i = 0; i < above.Length; i++)
        {
            if (above[i] is not { } expected)
            {
                continue;
            }

            lines.Add(expected == id
                ? new GraphLine(GraphLineKind.IntoCommit, i, lane)
                : new GraphLine(GraphLineKind.Through, i, moved.GetValueOrDefault(i, i)));
        }

        foreach (var parentLane in parentLanes.Distinct())
        {
            lines.Add(new GraphLine(GraphLineKind.FromCommit, lane, parentLane));
        }

        return new GraphRow(lane, lines);
    }

    /// <summary>The first free lane at or after <paramref name="from"/>, adding one at the right when none is free.</summary>
    private static int FreeLane(List<string?> lanes, int from)
    {
        while (lanes.Count <= from)
        {
            lanes.Add(null);
        }

        for (var i = from; i < lanes.Count; i++)
        {
            if (lanes[i] is null)
            {
                return i;
            }
        }

        lanes.Add(null);
        return lanes.Count - 1;
    }
}
