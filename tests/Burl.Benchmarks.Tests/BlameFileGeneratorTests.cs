using Burl.Benchmarks.Generation;
using Burl.Testing;

namespace Burl.Benchmarks.Tests;

public sealed class BlameFileGeneratorTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("burl-blame-");

    public void Dispose() => TestDirectory.Delete(_directory.FullName);

    [Fact]
    public void BuildsOneLongFileChangedByEveryCommit()
    {
        var path = Path.Combine(_directory.FullName, "repo");

        BlameFileGenerator.Generate(path, lines: 200, commits: 30, linesPerCommit: 3);

        Git(path, "rev-list", "--count", "main").ShouldBe("31");
        Git(path, "ls-tree", "-r", "--name-only", "main").ShouldBe(BlameFileGenerator.FilePath);
        Git(path, "show", $"main:{BlameFileGenerator.FilePath}").Split('\n').Length.ShouldBe(200);
        Git(path, "log", "--format=%H", "main", "--", BlameFileGenerator.FilePath).Split('\n').Length.ShouldBe(31);
    }

    private static string Git(string directory, params string[] arguments) => GitCli.Expect(directory, null, arguments);
}
