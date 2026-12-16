using System.Globalization;
using System.Text;
using BenchmarkDotNet.Attributes;
using Burl.Benchmarks.Generation;
using Burl.Core.Diff;
using Burl.Core.Parsing;

namespace Burl.Benchmarks.Micro;

/// <summary>Parsers on real git output from a repository built in the setup.</summary>
[MemoryDiagnoser]
public class ParserBenchmarks
{
    private DirectoryInfo _repository = null!;
    private byte[] _status = [];
    private byte[] _hunks = [];

    [GlobalSetup]
    public void Setup()
    {
        _repository = Directory.CreateTempSubdirectory("burl-micro-");
        var path = _repository.FullName;
        GitCommand.Run(path, "init", "--quiet", "--initial-branch=main");
        for (var i = 0; i < 5000; i++)
        {
            Write(path, string.Create(CultureInfo.InvariantCulture, $"dir{i % 50}/file{i}.txt"), "one\n");
        }

        var lines = Enumerable.Range(0, 20_000).Select(i => string.Create(CultureInfo.InvariantCulture, $"line {i}"));
        Write(path, "big.txt", string.Join('\n', lines) + "\n");
        GitCommand.Run(path, "add", "-A");
        GitCommand.Run(path, "commit", "--quiet", "-m", "Initial");

        for (var i = 0; i < 5000; i += 2)
        {
            Write(path, string.Create(CultureInfo.InvariantCulture, $"dir{i % 50}/file{i}.txt"), "two\n");
            Write(path, string.Create(CultureInfo.InvariantCulture, $"new/file{i}.txt"), "new\n");
        }

        Write(path, "big.txt", string.Join('\n', lines.Select((l, i) => i % 10 == 0 ? l + " changed" : l)) + "\n");
        _status = GitCommand.Run(path, "status", "--porcelain=v2", "-z", "--branch", "--untracked-files=all");
        _hunks = GitCommand.Run(path, "diff", "-U0", "--no-color", "--", "big.txt");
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
    public int StatusParser_5000_entries() => StatusParser.Parse(_status).Entries.Count;

    [Benchmark]
    public int HunkParser_2000_hunks() => HunkParser.Parse(_hunks).Hunks.Count;

    private static void Write(string repository, string path, string content)
    {
        var full = Path.Combine(repository, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content, new UTF8Encoding(false));
    }
}
