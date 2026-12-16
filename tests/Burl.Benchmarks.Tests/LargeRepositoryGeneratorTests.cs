using Burl.Benchmarks.Generation;
using Burl.Testing;

namespace Burl.Benchmarks.Tests;

public sealed class LargeRepositoryGeneratorTests : IDisposable
{
    private static readonly LargeRepositoryOptions Small = new(Files: 300, Directories: 30, Commits: 25_000, MergeEvery: 10, Branches: 7);

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("burl-large-");

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_directory.FullName, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        _directory.Delete(recursive: true);
    }

    [Fact]
    public void BuildsTheRequestedShape()
    {
        var path = Path.Combine(_directory.FullName, "repo");

        LargeRepositoryGenerator.Generate(path, Small, TextWriter.Null);

        Git(path, "rev-list", "--count", "main").ShouldBe("25000");
        int.Parse(Git(path, "rev-list", "--merges", "--count", "main"), System.Globalization.CultureInfo.InvariantCulture).ShouldBe(2499);
        Git(path, "ls-files").Split('\n').Length.ShouldBe(300);
        Git(path, "ls-files").Split('\n').Select(p => p[..p.LastIndexOf('/')]).Distinct().Count().ShouldBe(30);
        Git(path, "for-each-ref", "--format=%(refname)", "refs/heads/branch").Split('\n').Length.ShouldBe(7);
        Git(path, "tag", "--list").Split('\n').ShouldBe(["v1", "v2"]);
        Git(path, "status", "--porcelain").ShouldBeEmpty();
        File.Exists(Path.Combine(path, ".git", "objects", "info", "commit-graph")).ShouldBeTrue();
    }

    [Fact]
    public void SameOptionsBuildTheSameHistory()
    {
        var first = Path.Combine(_directory.FullName, "first");
        var second = Path.Combine(_directory.FullName, "second");
        var options = Small with { Commits = 500 };

        LargeRepositoryGenerator.Generate(first, options, TextWriter.Null);
        LargeRepositoryGenerator.Generate(second, options, TextWriter.Null);

        Git(first, "rev-parse", "main").ShouldBe(Git(second, "rev-parse", "main"));
    }

    [Fact]
    public void RefusesANonEmptyDirectory()
    {
        File.WriteAllText(Path.Combine(_directory.FullName, "file.txt"), "x");

        Should.Throw<ArgumentException>(() => LargeRepositoryGenerator.Generate(_directory.FullName, Small, TextWriter.Null));
    }

    [Theory]
    [InlineData(10, 20, 100, 10, 0)]
    [InlineData(100, 10, 100, 4, 0)]
    [InlineData(100, 10, 4, 5, 0)]
    [InlineData(100, 10, 100, 10, 101)]
    public void RejectsImpossibleShapes(int files, int directories, int commits, int mergeEvery, int branches) =>
        Should.Throw<ArgumentException>(() => new LargeRepositoryOptions(files, directories, commits, mergeEvery, branches).Validate());

    [Fact]
    public void SpreadsFilesOverTwoDirectoryLevels()
    {
        var options = new LargeRepositoryOptions();

        LargeRepositoryGenerator.FilePath(0, options).ShouldBe("d000/s000/file000000.txt");
        LargeRepositoryGenerator.FilePath(99_999, options).ShouldBe("d099/s099/file099999.txt");
    }

    private static string Git(string path, params string[] arguments) => GitCli.Expect(path, null, arguments).TrimEnd('\n');
}
