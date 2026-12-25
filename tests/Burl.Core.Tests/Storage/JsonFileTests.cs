using System.Text.Json;
using Burl.Core.Storage;
using NSubstitute;

namespace Burl.Core.Tests.Storage;

public sealed class JsonFileTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("burl-json-");
    private readonly List<DamagedFile> _reported = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public async Task WriteAsync_CreatesTheDirectoryAndRoundTripsWithoutATempFileLeft()
    {
        var path = Path.Combine(_directory.FullName, "nested", "settings.json");

        await JsonFile.WriteAsync(path, new Document("one", [1, 2]), Ct);
        await JsonFile.WriteAsync(path, new Document("two", [3]), Ct);

        var read = await ReadAsync(path);
        read!.Name.ShouldBe("two");
        read.Values.ShouldBe([3]);
        _reported.ShouldBeEmpty();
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
    public async Task WriteAsync_WaitsForAnotherProgramThatHasTheFileOpen()
    {
        var path = Path.Combine(_directory.FullName, "settings.json");
        await JsonFile.WriteAsync(path, new Document("one", [1]), Ct);
        Task write;
        await using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            write = JsonFile.WriteAsync(path, new Document("two", [2]), Ct);
            await Task.Delay(100, Ct);
        }

        await write;

        (await ReadAsync(path))!.Name.ShouldBe("two");
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("")]
    [InlineData("""{ "Values": [1] }""")]
    [InlineData("""{ "Name": null, "Values": [] }""")]
    public async Task ReadOrSetAsideAsync_KeepsADamagedFileAndReportsIt(string content)
    {
        var path = Path.Combine(_directory.FullName, "damaged.json");
        await File.WriteAllTextAsync(path, content, Ct);

        (await ReadAsync(path)).ShouldBeNull();

        var reported = _reported.ShouldHaveSingleItem();
        reported.Path.ShouldBe(path);
        reported.KeptAs.ShouldBe(path + ".damaged");
        reported.Reason.ShouldNotBeEmpty();
        reported.LeftOut.ShouldBeEmpty();
        File.Exists(path).ShouldBeFalse();
        (await File.ReadAllTextAsync(path + ".damaged", Ct)).ShouldBe(content);
    }

    [Theory]
    [InlineData(""" "Color": "Purple" """, "$.Color")]
    [InlineData(""" "Color": 1 """, "$.Color")]
    [InlineData(""" "Color": null """, "$.Color")]
    [InlineData(""" "Values": "two" """, "$.Values")]
    [InlineData(""" "Values": [1, "two", 3] """, "$.Values[1]")]
    [InlineData(""" "Parts": [{ "Id": "a" }, null, { "Id": "b" }] """, "$.Parts[1]")]
    [InlineData(""" "Parts": [{ "Id": "a" }, { "Size": 1 }, { "Id": "b" }] """, "$.Parts[1]")]
    [InlineData(""" "Parts": [{ "Id": "a" }, { "Id": "b" }, { "Id": "c", "Size": 99 }] """, "$.Parts[2].Size")]
    [InlineData(""" "Named": { "a.b": ["x", 5], "it's.b": ["y"], "a": ["z"] } """, "$.Named['a.b'][1]")]
    [InlineData(""" "Named": { "a.b": ["x"], "it's.b": "y", "it": ["z"] } """, "$.Named['it's.b']")]
    public async Task ReadOrSetAsideAsync_LeavesOutAValueThatDoesNotFitAndKeepsTheOthers(string property, string leftOut)
    {
        var path = Path.Combine(_directory.FullName, "settings.json");
        var content = $$"""{ "Name": "one", {{property}}, "Unknown": true, "Title": "kept" }""";
        await File.WriteAllTextAsync(path, content, Ct);

        var read = (await ReadAsync(path)).ShouldNotBeNull();

        read.Name.ShouldBe("one");
        read.Title.ShouldBe("kept");
        read.Color.ShouldBe(Color.Green);
        read.Parts.ShouldAllBe(part => part.Id.Length == 1 && part.Size == 0);
        var reported = _reported.ShouldHaveSingleItem();
        reported.LeftOut.ShouldBe([leftOut]);
        reported.Reason.ShouldNotBeEmpty();
        (await File.ReadAllTextAsync(reported.KeptAs.ShouldNotBeNull(), Ct)).ShouldBe(content);

        _reported.Clear();
        JsonSerializer.Serialize(await ReadAsync(path)).ShouldBe(JsonSerializer.Serialize(read));
        _reported.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("""{ "Name": "one", "Color": "Red", "Color": "Blue" }""")]
    [InlineData("""{ "Name": "one", "Parts": [{ "Id": "a", "Id": "b" }] }""")]
    public async Task ReadOrSetAsideAsync_SetsAFileWithAValueGivenTwiceAside(string content)
    {
        var path = Path.Combine(_directory.FullName, "settings.json");
        await File.WriteAllTextAsync(path, content, Ct);

        (await ReadAsync(path)).ShouldBeNull();

        var reported = _reported.ShouldHaveSingleItem();
        reported.KeptAs.ShouldBe(path + ".damaged");
        reported.LeftOut.ShouldBeEmpty();
        (await File.ReadAllTextAsync(path + ".damaged", Ct)).ShouldBe(content);
        File.Exists(path).ShouldBeFalse();
    }

    [Fact]
    public async Task ReadOrSetAsideAsync_LeavesOutEveryValueThatDoesNotFit()
    {
        var path = Path.Combine(_directory.FullName, "settings.json");
        await File.WriteAllTextAsync(path, """{ "Name": "one", "Color": "Purple", "Values": [null, 1, "x", 2, "y"], "Title": 5 }""", Ct);

        var read = (await ReadAsync(path)).ShouldNotBeNull();

        read.Values.ShouldBe([1, 2]);
        read.Title.ShouldBe("none");
        _reported.ShouldHaveSingleItem().LeftOut.ShouldBe(["$.Values[0]", "$.Values[1]", "$.Values[2]", "$.Color", "$.Title"]);
    }

    [Fact]
    public async Task ReadOrSetAsideAsync_GoesOnWithTheUsableValuesWhenNothingCanBeWritten()
    {
        var path = Path.Combine(_directory.FullName, "settings.json");
        await File.WriteAllTextAsync(path, """{ "Name": "one", "Color": "Purple" }""", Ct);
        Directory.CreateDirectory(path + ".damaged");

        (await ReadAsync(path)).ShouldNotBeNull().Name.ShouldBe("one");

        _reported.ShouldHaveSingleItem().KeptAs.ShouldBeNull();
        (await File.ReadAllTextAsync(path, Ct)).ShouldContain("Purple");
    }

    [Fact]
    public async Task ReadOrSetAsideAsync_IgnoresAMissingFile()
    {
        (await ReadAsync(Path.Combine(_directory.FullName, "none.json"))).ShouldBeNull();

        _reported.ShouldBeEmpty();
    }

    private Task<Document?> ReadAsync(string path)
    {
        var damagedFiles = Substitute.For<IDamagedFiles>();
        damagedFiles.When(files => files.Report(Arg.Any<DamagedFile>())).Do(call => _reported.Add(call.Arg<DamagedFile>()));
        return JsonFile.ReadOrSetAsideAsync<Document>(path, damagedFiles, FindInvalid, Ct);
    }

    private static string? FindInvalid(Document document)
    {
        var part = document.Parts.ToList().FindIndex(part => part.Size > 10);
        return part < 0 ? null : $"$.Parts[{part}].Size";
    }

    private enum Color
    {
        Green,
        Red,
    }

    private sealed record Part(string Id, int Size = 0);

    private sealed record Document(string Name, IReadOnlyList<int>? Values = null)
    {
        public IReadOnlyList<int> Values { get; init; } = Values ?? [];

        public string Title { get; init; } = "none";

        public Color Color { get; init; } = Color.Green;

        public IReadOnlyList<Part> Parts { get; init; } = [];

        public IReadOnlyDictionary<string, IReadOnlyList<string>> Named { get; init; } = new Dictionary<string, IReadOnlyList<string>>();
    }
}
