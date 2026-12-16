using Burl.Core.Storage;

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
    public async Task ReadAsync_FileWithNullDocumentThrows()
    {
        var path = Path.Combine(_directory.FullName, "null.json");
        await File.WriteAllTextAsync(path, "null", Ct);

        await Should.ThrowAsync<InvalidDataException>(() => JsonFile.ReadAsync<Document>(path, Ct));
    }

    private sealed record Document(string Name, IReadOnlyList<int> Values);
}
