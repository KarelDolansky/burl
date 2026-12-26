using Burl.Core.Files;
using Shouldly;

namespace Burl.Core.Tests.Files;

public sealed class SharedFileReaderTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("burl-shared-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Create(string name, string content)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public async Task OpenFile_CanBeDeletedRenamedAndRewrittenByOthers()
    {
        var deleted = Create("onto", "1234567");
        var renamed = Create("head-name", "refs/heads/feature");
        var rewritten = Create("msgnum", "1");
        await using var first = SharedFileReader.TryOpen(deleted).ShouldNotBeNull();
        await using var second = SharedFileReader.TryOpen(renamed).ShouldNotBeNull();
        await using var third = SharedFileReader.TryOpen(rewritten).ShouldNotBeNull();

        File.Delete(deleted);
        File.Move(renamed, renamed + ".moved");
        await File.WriteAllTextAsync(rewritten, "2", Token);

        File.Exists(deleted).ShouldBeFalse();
        File.Exists(renamed + ".moved").ShouldBeTrue();
    }

    [Fact]
    public void TryOpen_MissingFileOrDirectory_ReturnsNull()
    {
        SharedFileReader.TryOpen(Path.Combine(_directory, "missing")).ShouldBeNull();
        SharedFileReader.TryOpen(Path.Combine(_directory, "missing", "file")).ShouldBeNull();
        SharedFileReader.TryReadText(Path.Combine(_directory, "missing")).ShouldBeNull();
    }

    [Fact]
    public void TryReadText_ReadsAFileThatAnotherProgramHasOpen()
    {
        var path = Create("HEAD", "ref: refs/heads/main\n");
        using var open = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);

        SharedFileReader.TryReadText(path).ShouldBe("ref: refs/heads/main\n");
    }

    [Fact]
    public async Task ReadToEndAsync_ReadsTheWholeFile()
    {
        await using var stream = SharedFileReader.TryOpen(Create("a.txt", "content\n")).ShouldNotBeNull();

        var content = await SharedFileReader.ReadToEndAsync(stream, 100, Token);

        content.ShouldBe("content\n"u8.ToArray());
    }

    [Fact]
    public async Task ReadToEndAsync_MoreThanTheLimit_ReturnsNull()
    {
        await using var stream = SharedFileReader.TryOpen(Create("a.txt", "content\n")).ShouldNotBeNull();

        (await SharedFileReader.ReadToEndAsync(stream, 7, Token)).ShouldBeNull();
    }
}
