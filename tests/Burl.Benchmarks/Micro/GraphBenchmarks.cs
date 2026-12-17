using BenchmarkDotNet.Attributes;
using Burl.Benchmarks.Generation;
using Burl.Core.History;
using Burl.Core.Parsing;

namespace Burl.Benchmarks.Micro;

/// <summary>Commit graph layout on the topology of a generated repository with merges and extra branches.</summary>
[MemoryDiagnoser]
public class GraphBenchmarks
{
    private const int Commits = 20_000;

    private DirectoryInfo _repository = null!;
    private IReadOnlyList<(string Id, IReadOnlyList<string> Parents)> _history = [];
    private IReadOnlyList<(string Id, IReadOnlyList<string> Parents)> _page = [];
    private GraphState _pageStart = GraphState.Empty;

    [GlobalSetup]
    public void Setup()
    {
        _repository = Directory.CreateTempSubdirectory("burl-micro-graph-");
        var path = Path.Combine(_repository.FullName, "repository");
        var options = new LargeRepositoryOptions(Files: 1_000, Directories: 100, Commits: Commits, Branches: 50);
        LargeRepositoryGenerator.Generate(path, options, TextWriter.Null);
        var output = GitCommand.Run(path, "log", "-z", "--format=tformat:%H%x00%P", "--topo-order", "--parents", "--all");
        _history = LogParser.ParseParents(output);

        var middle = _history.Count / 2;
        _pageStart = GraphLayout.Advance(GraphState.Empty, _history.Take(middle));
        _page = _history.Skip(middle).Take(LogQuery.DefaultTake).ToList();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        foreach (var file in Directory.EnumerateFiles(_repository.FullName, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        _repository.Delete(recursive: true);
    }

    [Benchmark]
    public int GraphLayout_page_of_100() => GraphLayout.Continue(_pageStart, _page).Rows.Count;

    [Benchmark]
    public int GraphLayout_replay_20000() => GraphLayout.Advance(GraphState.Empty, _history).Lanes.Count;
}
