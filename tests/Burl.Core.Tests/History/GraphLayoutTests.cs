using System.Text;
using Burl.Core.History;
using Burl.Testing;

namespace Burl.Core.Tests.History;

public sealed class GraphLayoutTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void LinearHistoryStaysInOneLane()
    {
        Draw(("C", ["B"]), ("B", ["A"]), ("A", [])).ShouldBe(
        [
            "*  C",
            "*  B",
            "*  A",
        ]);
    }

    [Fact]
    public void MergeOpensASecondLaneUntilTheForkPoint()
    {
        Draw(("M", ["B", "T"]), ("T", ["A"]), ("B", ["A"]), ("A", [])).ShouldBe(
        [
            "*   M  >1",
            "|*  T",
            "*/  B",
            "*   A",
        ]);
    }

    [Fact]
    public void OctopusMergeOpensALanePerParent()
    {
        Draw(("M", ["A", "B", "C"]), ("C", ["R"]), ("B", ["R"]), ("A", ["R"]), ("R", [])).ShouldBe(
        [
            "*    M  >1 >2",
            "||*  C",
            "|*/  B",
            "*/   A",
            "*    R",
        ]);
    }

    [Fact]
    public void MultipleRootsEndTheirLanes()
    {
        Draw(("M", ["A", "X"]), ("X", []), ("A", [])).ShouldBe(
        [
            "*   M  >1",
            "|*  X",
            "*   A",
        ]);
    }

    [Fact]
    public void BranchesThatCrossInTimeKeepTheirLanes()
    {
        Draw(
            ("M2", ["A3", "B2"]),
            ("A3", ["M1"]),
            ("B2", ["B1"]),
            ("M1", ["A2", "B1"]),
            ("B1", ["A1"]),
            ("A2", ["A1"]),
            ("A1", [])).ShouldBe(
        [
            "*   M2  >1",
            "*|  A3",
            "|*  B2",
            "*|  M1  >1",
            "|*  B1",
            "*/  A2",
            "*   A1",
        ]);
    }

    [Fact]
    public void TwoTipsShareTheirCommonParentLane()
    {
        Draw(("X", ["P"]), ("Y", ["P"]), ("P", [])).ShouldBe(
        [
            "*   X",
            "|*  Y  >0",
            "*   P",
        ]);
    }

    [Fact]
    public void FreedLanesAreReused()
    {
        Draw(
            ("M2", ["M1", "C"]),
            ("C", ["M1"]),
            ("M1", ["A", "B"]),
            ("B", ["A"]),
            ("A", [])).ShouldBe(
        [
            "*   M2  >1",
            "|*  C  >0",
            "*   M1  >1",
            "|*  B  >0",
            "*   A",
        ]);
    }

    [Fact]
    public void PagesContinueTheGraphWithTheState()
    {
        var commits = Commits(("M", ["B", "T"]), ("T", ["A"]), ("B", ["A"]), ("A", []));

        var (all, _) = GraphLayout.Continue(GraphState.Empty, commits);
        var (first, state) = GraphLayout.Continue(GraphState.Empty, commits[..2]);
        var (second, end) = GraphLayout.Continue(state, commits[2..]);

        first.Concat(second).Select(Describe).ShouldBe(all.Select(Describe));
        state.Lanes.ShouldBe(["B", "A"]);
        end.Lanes.ShouldBeEmpty();
    }

    [Fact]
    public async Task EveryLineLeadsFromACommitToItsParentInARealRepository()
    {
        BuildTangledHistory();

        var commits = await ReadLogAsync();
        var (rows, _) = GraphLayout.Continue(GraphState.Empty, commits);

        Edges(commits, rows).ShouldBe(
            commits.SelectMany(c => c.Parents.Select(p => (c.Id, p))),
            ignoreOrder: true);
    }

    [Fact]
    public async Task PagedLayoutMatchesTheWholeLayout()
    {
        BuildTangledHistory();
        var commits = await ReadLogAsync();

        var (whole, _) = GraphLayout.Continue(GraphState.Empty, commits);
        var paged = new List<GraphRow>();
        var state = GraphState.Empty;
        foreach (var chunk in commits.Chunk(3))
        {
            (var rows, state) = GraphLayout.Continue(state, chunk);
            paged.AddRange(rows);
        }

        paged.Select(Describe).ShouldBe(whole.Select(Describe));
    }

    [Fact]
    public async Task AdvanceReachesTheSameStateAsTheLayoutAtEveryPageBoundary()
    {
        BuildTangledHistory();
        var commits = await ReadLogAsync();
        var parents = commits.Select(c => (c.Id, c.Parents)).ToList();

        for (var count = 0; count <= commits.Count; count++)
        {
            var (_, laidOut) = GraphLayout.Continue(GraphState.Empty, commits.Take(count).ToList());
            GraphLayout.Advance(GraphState.Empty, parents.Take(count)).Lanes.ShouldBe(laidOut.Lanes, $"after {count} commits");
        }
    }

    [Fact]
    public void ANarrowGraphKeepsOnlyTheLinesThatReachItsLanes()
    {
        var row = new GraphRow(2, [
            new GraphLine(GraphLineKind.Through, 0, 0),
            new GraphLine(GraphLineKind.Through, 3, 1),
            new GraphLine(GraphLineKind.IntoCommit, 2, 2),
            new GraphLine(GraphLineKind.FromCommit, 2, 0),
        ]);

        row.Within(2).Lines.ShouldBe([row.Lines[0], row.Lines[1], row.Lines[3]]);
        row.Within(2).Lane.ShouldBe(2);
        row.Within(3).ShouldBeSameAs(row);
    }

    /// <summary>
    /// Follows every line from the commit it leaves, through the rows below, to the commit it enters, using only the
    /// rows' lines. Returns (commit, parent) pairs.
    /// </summary>
    private static List<(string Child, string Parent)> Edges(IReadOnlyList<CommitSummary> commits, IReadOnlyList<GraphRow> rows)
    {
        var edges = new List<(string, string)>();
        var carried = new Dictionary<int, HashSet<string>>();
        for (var r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            var next = new Dictionary<int, HashSet<string>>();
            foreach (var line in row.Lines)
            {
                switch (line.Kind)
                {
                    case GraphLineKind.Through:
                        carried.ContainsKey(line.From).ShouldBeTrue($"row {r}: a line passes lane {line.From}, which is empty");
                        Add(next, line.To, carried[line.From]);
                        break;
                    case GraphLineKind.IntoCommit:
                        line.To.ShouldBe(row.Lane);
                        carried.ContainsKey(line.From).ShouldBeTrue($"row {r}: a line enters from lane {line.From}, which is empty");
                        edges.AddRange(carried[line.From].Select(child => (child, commits[r].Id)));
                        break;
                    case GraphLineKind.FromCommit:
                        line.From.ShouldBe(row.Lane);
                        Add(next, line.To, [commits[r].Id]);
                        break;
                    default:
                        throw new InvalidOperationException(line.Kind.ToString());
                }
            }

            row.Lines.Where(l => l.Kind != GraphLineKind.FromCommit).Select(l => l.From)
                .ShouldBe(carried.Keys, ignoreOrder: true, $"row {r}: every occupied lane continues");
            carried = next;
        }

        return edges;
    }

    private static void Add(Dictionary<int, HashSet<string>> lanes, int lane, IEnumerable<string> children)
    {
        if (!lanes.TryGetValue(lane, out var set))
        {
            lanes[lane] = set = [];
        }

        set.UnionWith(children);
    }

    private static string Describe(GraphRow row) => $"{row.Lane}: {string.Join(", ", row.Lines)}";

    private static CommitSummary[] Commits(params (string Id, string[] Parents)[] commits) =>
        [.. commits.Select(c => new CommitSummary(c.Id, c.Parents, "Alice Example", "alice@example.com", DateTimeOffset.UnixEpoch, c.Id))];

    /// <summary>
    /// Lays out the commits and draws one text line per row: the lanes (<c>*</c> the commit, <c>|</c> a line passing),
    /// the commit, then <c>&lt;n</c> for a line from another lane into the commit and <c>&gt;n</c> for a line to a
    /// parent in another lane.
    /// </summary>
    private static List<string> Draw(params (string Id, string[] Parents)[] commits)
    {
        var (rows, _) = GraphLayout.Continue(GraphState.Empty, Commits(commits));
        var width = rows.Max(r => r.Lines.Select(l => Math.Max(l.From, l.To)).Append(r.Lane).Max()) + 1;
        return [.. rows.Select((row, i) =>
        {
            var lanes = new StringBuilder(new string(' ', width));
            foreach (var line in row.Lines.Where(l => l.Kind == GraphLineKind.Through))
            {
                lanes[line.From] = line.To == line.From ? '|' : line.To < line.From ? '/' : '\\';
            }

            lanes[row.Lane] = '*';
            var marks = row.Lines
                .Where(l => l.Kind == GraphLineKind.IntoCommit && l.From != row.Lane).Select(l => $"<{l.From}")
                .Concat(row.Lines.Where(l => l.Kind == GraphLineKind.FromCommit && l.To != row.Lane).Select(l => $">{l.To}"))
                .ToList();
            return $"{lanes}  {commits[i].Id}{(marks.Count == 0 ? string.Empty : "  " + string.Join(' ', marks))}";
        })];
    }

    private void BuildTangledHistory()
    {
        _repository.WriteFile("a.txt", "0\n");
        _repository.Commit("Root");
        for (var round = 0; round < 3; round++)
        {
            _repository.Git("switch", "--quiet", "--create", $"topic{round}");
            _repository.WriteFile($"t{round}.txt", "1\n");
            _repository.Commit($"Topic {round}.1");
            _repository.Git("switch", "--quiet", "main");
            _repository.WriteFile("a.txt", $"{round}.1\n");
            _repository.Commit($"Main {round}.1");
            _repository.Git("switch", "--quiet", $"topic{round}");
            _repository.Git("merge", "--quiet", "--no-edit", "main");
            _repository.WriteFile($"t{round}.txt", "2\n");
            _repository.Commit($"Topic {round}.2");
            _repository.Git("switch", "--quiet", "main");
            _repository.WriteFile("a.txt", $"{round}.2\n");
            _repository.Commit($"Main {round}.2");
        }

        _repository.Git("merge", "--quiet", "--no-edit", "topic0", "topic1", "topic2");
        _repository.Git("switch", "--quiet", "--orphan", "other");
        _repository.WriteFile("o.txt", "o\n");
        _repository.Commit("Other root");
        _repository.Git("switch", "--quiet", "main");
        _repository.Git("merge", "--quiet", "--no-edit", "--allow-unrelated-histories", "other");
    }

    private async Task<IReadOnlyList<CommitSummary>> ReadLogAsync()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var page = await HistoryService.GetLogAsync(context, new LogQuery { AllRefs = true, Take = LogQuery.MaxTake }, new HistoryOptions(), new HistoryCache(), Token);
        return page.Commits;
    }
}
