using Burl.Core.Storage;
using NSubstitute;

namespace Burl.Core.Tests.Storage;

public sealed class JsonFileTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("burl-json-");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public async Task ReadAsync_MissingFileIsNull()
    {
        (await JsonFile.ReadAsync<Document>(Path.Combine(_directory.FullName, "none.json"), Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task WriteAsync_CreatesTheDirectoryAndRoundTripsWithoutATempFileLeft()
    {
        var path = Path.Combine(_directory.FullName, "nested", "settings.json");

        await JsonFile.WriteAsync(path, new Document("one", [1, 2]), Ct);
        await JsonFile.WriteAsync(path, new Document("two", [3]), Ct);

        var read = await JsonFile.ReadAsync<Document>(path, Ct);
        read!.Name.ShouldBe("two");
        read.Values.ShouldBe([3]);
        Directory.GetFiles(Path.GetDirectoryName(path)!).ShouldBe([path]);
    }

    [Fact]
    public async Task WriteAsync_LeavesNoTempFileWhenItFails()
    {
        var path = Directory.CreateDirectory(Path.Combine(_directory.FullName, "settings.json")).FullName;

        var failure = await Record.ExceptionAsync(() => JsonFile.WriteAsync(path, new Document("one", [1]), Ct));

        (failure is IOException or UnauthorizedAccessException).ShouldBeTrue(failure?.ToString());
        _directory.EnumerateFileSystemInfos().Select(entry => entry.Name).ShouldBe(["settings.json"]);
    }

    [Fact]
    public async Task ReadAsync_FileWithNullDocumentThrows()
    {
        var path = Path.Combine(_directory.FullName, "null.json");
        await File.WriteAllTextAsync(path, "null", Ct);

        await Should.ThrowAsync<InvalidDataException>(() => JsonFile.ReadAsync<Document>(path, Ct));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("null")]
    [InlineData("")]
    [InlineData("""{ "Name": null, "Values": [] }""")]
    [InlineData("""{ "Name": "one", "Values": "two" }""")]
    public async Task ReadOrSetAsideAsync_KeepsADamagedFileAndReportsIt(string content)
    {
        var path = Path.Combine(_directory.FullName, "damaged.json");
        await File.WriteAllTextAsync(path, content, Ct);
        var damagedFiles = Substitute.For<IDamagedFiles>();

        (await JsonFile.ReadOrSetAsideAsync<Document>(path, damagedFiles, Ct)).ShouldBeNull();

        damagedFiles.Received(1).Report(Arg.Is<DamagedFile>(file => file.Path == path && file.KeptAs == path + ".damaged" && file.Reason.Length > 0));
        File.Exists(path).ShouldBeFalse();
        (await File.ReadAllTextAsync(path + ".damaged", Ct)).ShouldBe(content);
    }

    [Fact]
    public async Task ReadOrSetAsideAsync_ReadsAGoodFileAndIgnoresAMissingOne()
    {
        var path = Path.Combine(_directory.FullName, "good.json");
        await JsonFile.WriteAsync(path, new Document("one", [1]), Ct);
        var damagedFiles = Substitute.For<IDamagedFiles>();

        (await JsonFile.ReadOrSetAsideAsync<Document>(path, damagedFiles, Ct))!.Name.ShouldBe("one");
        (await JsonFile.ReadOrSetAsideAsync<Document>(path + ".none", damagedFiles, Ct)).ShouldBeNull();

        damagedFiles.DidNotReceiveWithAnyArgs().Report(default!);
    }

    private sealed record Document(string Name, IReadOnlyList<int> Values);
}
