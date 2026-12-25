using System.Text;
using Burl.Core.Content;
using Burl.Core.Diff;
using Burl.Core.Git;
using Burl.Core.Storage;
using Burl.Core.Tests.Infrastructure;
using Microsoft.Extensions.Options;

namespace Burl.Core.Tests.Diff;

public sealed class FilePairServiceTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("burl-pair-").FullName;
    private readonly SessionTempDirectory _temp = new();
    private readonly FilePairService _service;

    public FilePairServiceTests() =>
        _service = new FilePairService(
            new FileContentReader(Options.Create(new ContentOptions { MaxInlineBytes = 1000 }), Options.Create(new GitOptions())),
            Runners.Create(),
            _temp);

    public void Dispose()
    {
        _temp.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task ComparesTheTextOfTwoFiles()
    {
        var diff = await CompareAsync(Write("old.txt", "one\ntwo\nthree\n"), Write("new.txt", "one\nTWO\nthree\nfour\n"));

        diff.Old.Text.ShouldBe("one\ntwo\nthree\n");
        diff.Current.Text.ShouldBe("one\nTWO\nthree\nfour\n");
        diff.Hunks.ShouldBe([new Hunk(2, 1, 2, 1), new Hunk(3, 0, 4, 1)]);
    }

    [Fact]
    public async Task IgnoresWhitespaceWhenAsked()
    {
        var diff = await CompareAsync(Write("old.txt", "a b\n"), Write("new.txt", "a  b\n"), WhitespaceMode.IgnoreAll);

        diff.Hunks.ShouldBeEmpty();
    }

    [Fact]
    public async Task AMissingSideIsAnAddedOrDeletedFile()
    {
        var file = Write("a.txt", "one\ntwo\n");

        var added = await CompareAsync(null, file);
        var deleted = await CompareAsync(file, null);

        added.Old.Kind.ShouldBe(ContentKind.Missing);
        added.Hunks.ShouldBe([new Hunk(0, 0, 1, 2)]);
        deleted.Current.Kind.ShouldBe(ContentKind.Missing);
        deleted.Hunks.ShouldBe([new Hunk(1, 2, 0, 0)]);
        await Should.ThrowAsync<ArgumentException>(() => CompareAsync(null, null));
    }

    [Fact]
    public async Task FilesInDifferentEncodingsAreComparedAsShown()
    {
        var utf16 = Path.Combine(_directory, "utf16.txt");
        await File.WriteAllTextAsync(utf16, "one\r\ntwo\r\n", Encoding.Unicode, Token);

        var diff = await CompareAsync(utf16, Write("utf8.txt", "one\ntwo\n"));

        diff.Old.Encoding.ShouldBe("utf-16");
        diff.Hunks.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("one\ntwo\n", "one\r\ntwo\r\n", LineEndingStyle.CrLf, true)]
    [InlineData("one\ntwo\n", "one\r\nTWO\r\n", LineEndingStyle.CrLf, false)]
    [InlineData("one\ntwo\n", "one\rtwo\r", LineEndingStyle.Cr, true)]
    [InlineData("one\ntwo\n", "one\r\ntwo\n", LineEndingStyle.Mixed, true)]
    public async Task TellsLineEndingsThatDiffer(string old, string current, LineEndingStyle style, bool only)
    {
        var diff = await CompareAsync(Write("old.txt", old), Write("new.txt", current));

        diff.Hunks.Count.ShouldBe(only ? 0 : 1);
        diff.LineEndings.ShouldBe(new LineEndingChange(LineEndingStyle.Lf, style, only));
    }

    [Theory]
    [InlineData("one\r\n", "two\r\n")]
    [InlineData("one\n", "")]
    [InlineData("one", "one\r\n")]
    public async Task SameOrMissingLineEndingsDoNotDiffer(string old, string current)
    {
        var diff = await CompareAsync(Write("old.txt", old), Write("new.txt", current));

        diff.LineEndings.ShouldBeNull();
    }

    [Fact]
    public async Task BinaryFilesHaveNoHunks()
    {
        var binary = Path.Combine(_directory, "data.bin");
        await File.WriteAllBytesAsync(binary, [0, 1, 2], Token);

        var diff = await CompareAsync(binary, Write("a.txt", "a\n"));

        diff.Old.Kind.ShouldBe(ContentKind.Binary);
        diff.Hunks.ShouldBeEmpty();
    }

    [Fact]
    public async Task LargeFilesAreLoadedOnRequest()
    {
        var large = Write("large.txt", new string('x', 1001));

        (await CompareAsync(null, large)).Current.Kind.ShouldBe(ContentKind.TooLarge);
        var full = await _service.CompareAsync(null, large, WhitespaceMode.None, full: true, encoding: null, Token);
        full.Current.Kind.ShouldBe(ContentKind.Text);
        full.Hunks.ShouldHaveSingleItem();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Task<FilePairDiff> CompareAsync(string? old, string? current, WhitespaceMode whitespace = WhitespaceMode.None) =>
        _service.CompareAsync(old, current, whitespace, full: false, encoding: null, Token);

    private string Write(string name, string content)
    {
        var file = Path.Combine(_directory, name);
        File.WriteAllText(file, content);
        return file;
    }
}
