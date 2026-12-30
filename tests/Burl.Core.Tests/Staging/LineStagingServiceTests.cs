using System.Text;
using Burl.Core.Content;
using Burl.Core.Diff;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Trust;
using Burl.Core.Writing;
using Burl.Testing;
using NSubstitute;

namespace Burl.Core.Tests.Staging;

public sealed class LineStagingServiceTests : IDisposable
{
    private const string Original = "one\ntwo\nthree\nfour\nfive\nsix\nseven\neight\nnine\n";
    private readonly TestRepository _repository = TestRepository.Create();

    public LineStagingServiceTests()
    {
        _repository.WriteFile("a.txt", Original);
        _repository.Commit("Initial");
    }

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RepositoryWriter Writer => Writers.Create();

    [Fact]
    public async Task StageLinesAsync_StagesOneChangeOfMany()
    {
        _repository.WriteFile("a.txt", "one\nTWO\nthree\nfour\nFIVE\nsix\nseven\nEIGHT\nnine\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var hunks = await WorkingTreeHunksAsync(context);
        hunks.Count.ShouldBe(3);

        await LineStagingService.StageLinesAsync(Writer, context, "a.txt", Whole(hunks, 1), Token);

        Index().ShouldBe("one\ntwo\nthree\nfour\nFIVE\nsix\nseven\neight\nnine\n");
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("one\nTWO\nthree\nfour\nFIVE\nsix\nseven\nEIGHT\nnine\n");
    }

    [Fact]
    public async Task StageLinesAsync_RefusesAFileThatIsAnotherTrackedOneToo()
    {
        Assert.SkipUnless(Path.Exists(_repository.FullPath(".GIT")), "The file system tells upper and lower case apart.");
        _repository.Git("-c", "core.ignoreCase=false", "update-index", "--add", "--cacheinfo", $"100644,{_repository.Git("rev-parse", ":a.txt")},A.txt");
        _repository.WriteFile("a.txt", "ONE\ntwo\nthree\nfour\nfive\nsix\nseven\neight\nnine\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var hunks = await WorkingTreeHunksAsync(context);
        var before = _repository.Git("ls-files", "--stage");

        (await Should.ThrowAsync<StagedOtherwiseException>(() => LineStagingService.StageLinesAsync(Writer, context, "a.txt", Whole(hunks, 0), Token)))
            .LeftOut.Colliding.Paths.ShouldBe(["a.txt"]);

        _repository.Git("ls-files", "--stage").ShouldBe(before);
    }

    [Fact]
    public async Task StageLinesAsync_RefusesALinkWhoseTextIsNoPath()
    {
        _repository.Git("config", "core.symlinks", "false");
        _repository.Git("update-index", "--add", "--cacheinfo", $"120000,{_repository.Git("rev-parse", ":a.txt")},a.txt");
        _repository.WriteFile("a.txt", "ONE\ntwo\nthree\nfour\nfive\nsix\nseven\neight\nnine\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var hunks = await WorkingTreeHunksAsync(context);
        var before = _repository.Git("ls-files", "--stage");

        (await Should.ThrowAsync<StagedOtherwiseException>(() => LineStagingService.StageLinesAsync(Writer, context, "a.txt", Whole(hunks, 0), Token)))
            .LeftOut.BrokenLinks.ShouldBe(["a.txt"]);

        _repository.Git("ls-files", "--stage").ShouldBe(before);
    }

    [Fact]
    public async Task StageLinesAsync_FindsTheShownChangeAmongVeryManyInALongFile()
    {
        const int Lines = 40_000;
        string Text(Func<int, bool> isChanged) => string.Concat(Enumerable.Range(1, Lines).Select(line => isChanged(line) ? $"changed {line}\n" : $"row {line}\n"));
        _repository.WriteFile("data.txt", Text(_ => false)).Commit("Data");
        _repository.WriteFile("data.txt", Text(line => line % 2 == 0));
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var hunks = (await DiffService.GetHunksAsync(context, FileSide.Index, FileSide.WorkingTree, "data.txt", null, WhitespaceMode.None, Token)).Hunks;
        hunks.Count.ShouldBe(Lines / 2);

        await LineStagingService.StageLinesAsync(Writer, context, "data.txt", Whole(hunks, 4999), Token);

        _repository.Git("show", ":data.txt").ShouldBe(Text(line => line == 10_000).TrimEnd());
    }

    [Fact]
    public async Task StageLinesAsync_StagesOnlyTheSelectedLinesOfAChange()
    {
        _repository.WriteFile("a.txt", "one\nTWO\nTHREE\nfour\nfive\nsix\nseven\neight\nnine\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var hunks = await WorkingTreeHunksAsync(context);

        await LineStagingService.StageLinesAsync(Writer, context, "a.txt", new LineSelection(hunks, [3], [2]), Token);

        Index().ShouldBe("one\ntwo\nTWO\nfour\nfive\nsix\nseven\neight\nnine\n");
    }

    [Fact]
    public async Task StageLinesAsync_KeepsLaterChangesInPlaceAfterAnEarlierOneChangedTheLineCount()
    {
        _repository.WriteFile("a.txt", "one\nnew 1\nnew 2\ntwo\nthree\nfour\nfive\nsix\nseven\neight\nnine\nten\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var hunks = await WorkingTreeHunksAsync(context);

        await LineStagingService.StageLinesAsync(Writer, context, "a.txt", new LineSelection(hunks, [], [2, 12]), Token);

        Index().ShouldBe("one\nnew 1\ntwo\nthree\nfour\nfive\nsix\nseven\neight\nnine\nten\n");
    }

    [Fact]
    public async Task UnstageLinesAsync_PutsOnlyTheSelectedLinesBackToHead()
    {
        _repository.WriteFile("a.txt", "one\nTWO\nthree\nfour\nfive\nsix\nseven\nEIGHT\nnine\nten\n");
        _repository.Git("add", "a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var hunks = await StagedHunksAsync(context);
        hunks.Count.ShouldBe(3);

        await LineStagingService.UnstageLinesAsync(Writer, context, "a.txt", new LineSelection(hunks, [8], [8, 10]), Token);

        Index().ShouldBe("one\nTWO\nthree\nfour\nfive\nsix\nseven\neight\nnine\n");
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("one\nTWO\nthree\nfour\nfive\nsix\nseven\nEIGHT\nnine\nten\n");
    }

    [Fact]
    public async Task UnstageLinesAsync_KeepsTheLinesOfADeletedFile()
    {
        var staged = "one\nTWO\nthree\nfour\nfive\nsix\nseven\neight\nnine\n";
        _repository.WriteFile("a.txt", staged).Git("add", "a.txt");
        _repository.DeleteFile("a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var hunks = await StagedHunksAsync(context);

        (await Should.ThrowAsync<FilesInTheWayException>(() => LineStagingService.UnstageLinesAsync(Writer, context, "a.txt", Whole(hunks, 0), Token)))
            .Kind.ShouldBe(InTheWay.DeletedSinceStaged);

        Index().ShouldBe(staged);
    }

    [Fact]
    public async Task UnstageLinesAsync_UnstagesARemovalOnly()
    {
        _repository.WriteFile("a.txt", "one\nthree\nfour\nfive\nsix\nseven\neight\nNINE\n");
        _repository.Git("add", "a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var hunks = await StagedHunksAsync(context);

        await LineStagingService.UnstageLinesAsync(Writer, context, "a.txt", new LineSelection(hunks, [2], []), Token);

        Index().ShouldBe("one\ntwo\nthree\nfour\nfive\nsix\nseven\neight\nNINE\n");
    }

    [Fact]
    public async Task StageLinesAsync_KeepsTheBytesOfLineEndingsAndEncodings()
    {
        var latin1 = Encoding.Latin1;
        _repository.WriteFile("b.txt", latin1.GetBytes("café\r\nnaïve\r\nend\r\n"));
        _repository.Commit("Latin-1 with CRLF");
        _repository.WriteFile("b.txt", latin1.GetBytes("café\r\nnaïve à la carte\r\nend\r\nmore\r\n"));
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var hunks = (await DiffService.GetHunksAsync(context, FileSide.Index, FileSide.WorkingTree, "b.txt", null, WhitespaceMode.None, Token)).Hunks;

        await LineStagingService.StageLinesAsync(Writer, context, "b.txt", Whole(hunks, 0), Token);

        (await IndexBytesAsync("b.txt")).ShouldBe(latin1.GetBytes("café\r\nnaïve à la carte\r\nend\r\n"));
    }

    [Fact]
    public async Task StageLinesAsync_AddsLinesAfterALastLineWithoutNewline()
    {
        _repository.WriteFile("c.txt", "first\nlast");
        _repository.Commit("No final newline");
        _repository.WriteFile("c.txt", "first\nlast\nadded\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var hunks = (await DiffService.GetHunksAsync(context, FileSide.Index, FileSide.WorkingTree, "c.txt", null, WhitespaceMode.None, Token)).Hunks;

        await LineStagingService.StageLinesAsync(Writer, context, "c.txt", Whole(hunks, 0), Token);

        Encoding.UTF8.GetString(await IndexBytesAsync("c.txt")).ShouldBe("first\nlast\nadded\n");
    }

    [Theory]
    [InlineData("first\nlast", "first\nnew 1\nnew 2", new int[0], new[] { 2 }, "first\nlast\nnew 1\n")]
    [InlineData("first\nlast", "first\nnew 1\nnew 2", new int[0], new[] { 3 }, "first\nlast\nnew 2")]
    [InlineData("first\nlast", "first\nnew 1\nnew 2", new[] { 2 }, new[] { 2 }, "first\nnew 1\n")]
    [InlineData("first\nlast", "first\nlast\nadded\n", new int[0], new[] { 3 }, "first\nlast\nadded\n")]
    [InlineData("first\nsecond\nlast", "new\n", new[] { 2 }, new[] { 1 }, "first\nlast\nnew\n")]
    [InlineData("first\nlast\n", "first\nnew 1\nnew 2", new int[0], new[] { 3 }, "first\nlast\nnew 2")]
    [InlineData("first\nsame\nsame", "first\nsame\n", new[] { 3 }, new int[0], "first\nsame\n")]
    [InlineData("first\nsame\nsame", "new\nfirst\nsame\n", new[] { 3 }, new[] { 1 }, "new\nfirst\nsame\n")]
    public async Task StageLinesAsync_KeepsLinesApartWithoutAFinalNewline(string index, string workingTree, int[] removed, int[] added, string expected)
    {
        _repository.WriteFile("c.txt", index);
        _repository.Commit("Before");
        _repository.WriteFile("c.txt", workingTree);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var hunks = (await DiffService.GetHunksAsync(context, FileSide.Index, FileSide.WorkingTree, "c.txt", null, WhitespaceMode.None, Token)).Hunks;

        await LineStagingService.StageLinesAsync(Writer, context, "c.txt", new LineSelection(hunks, removed, added), Token);

        Encoding.UTF8.GetString(await IndexBytesAsync("c.txt")).ShouldBe(expected);
    }

    [Theory]
    [InlineData("first\nlast", "first\nnew 1\nnew 2\n", new[] { 2 }, new int[0], "first\nlast\nnew 1\nnew 2\n")]
    [InlineData("first\nlast", "first\nnew 1\nnew 2\n", new[] { 2 }, new[] { 2 }, "first\nlast\nnew 2\n")]
    [InlineData("first\nlast", "first\nnew 1\nnew 2", new[] { 2 }, new[] { 3 }, "first\nlast\nnew 1\n")]
    [InlineData("first\nlast", "first\nnew 1\nnew 2", new int[0], new[] { 3 }, "first\nnew 1\n")]
    [InlineData("first\nlast", "first\nnew 1\nnew 2\n", new[] { 2 }, new[] { 2, 3 }, "first\nlast")]
    [InlineData("first\nsame\n", "first\nsame\nsame", new int[0], new[] { 3 }, "first\nsame\n")]
    [InlineData("first\nsame\n", "new\nfirst\nsame\nsame", new int[0], new[] { 1, 4 }, "first\nsame\n")]
    public async Task UnstageLinesAsync_KeepsLinesApartWithoutAFinalNewline(string head, string index, int[] removed, int[] added, string expected)
    {
        _repository.WriteFile("c.txt", head);
        _repository.Commit("Before");
        _repository.WriteFile("c.txt", index);
        _repository.Git("add", "c.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var hunks = (await DiffService.GetHunksAsync(context, new FileSide(FileSideKind.Revision, "HEAD"), FileSide.Index, "c.txt", null, WhitespaceMode.None, Token)).Hunks;

        await LineStagingService.UnstageLinesAsync(Writer, context, "c.txt", new LineSelection(hunks, removed, added), Token);

        Encoding.UTF8.GetString(await IndexBytesAsync("c.txt")).ShouldBe(expected);
    }

    [Fact]
    public async Task StageLinesAsync_RefusesWhenTheDiffChanged()
    {
        _repository.WriteFile("a.txt", "one\nTWO\nthree\nfour\nfive\nsix\nseven\neight\nnine\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var hunks = await WorkingTreeHunksAsync(context);
        _repository.WriteFile("a.txt", "ONE\nTWO\nthree\nfour\nfive\nsix\nseven\neight\nnine\n");

        await Should.ThrowAsync<DiffChangedException>(() =>
            LineStagingService.StageLinesAsync(Writer, context, "a.txt", Whole(hunks, 0), Token));

        Index().ShouldBe(Original);
    }

    [Fact]
    public async Task StageLinesAsync_RefusesLinesThatAreNotChanges()
    {
        _repository.WriteFile("a.txt", "one\nTWO\nthree\nfour\nfive\nsix\nseven\neight\nnine\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var hunks = await WorkingTreeHunksAsync(context);

        await Should.ThrowAsync<ArgumentException>(() =>
            LineStagingService.StageLinesAsync(Writer, context, "a.txt", new LineSelection(hunks, [], [5]), Token));
        await Should.ThrowAsync<ArgumentException>(() =>
            LineStagingService.StageLinesAsync(Writer, context, "a.txt", new LineSelection(hunks, [], []), Token));
    }

    [Fact]
    public async Task UnstageLinesAsync_RefusesANewFile()
    {
        _repository.WriteFile("new.txt", "new\n");
        _repository.Git("add", "new.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var hunks = (await DiffService.GetHunksAsync(context, new FileSide(FileSideKind.Revision, "HEAD"), FileSide.Index, "new.txt", null, WhitespaceMode.None, Token)).Hunks;

        await Should.ThrowAsync<ArgumentException>(() =>
            LineStagingService.UnstageLinesAsync(Writer, context, "new.txt", Whole(hunks, 0), Token));
    }

    private static LineSelection Whole(IReadOnlyList<Hunk> hunks, int index)
    {
        var hunk = hunks[index];
        return new LineSelection(
            hunks,
            [.. Enumerable.Range(hunk.OldStart, hunk.OldCount)],
            [.. Enumerable.Range(hunk.NewStart, hunk.NewCount)]);
    }

    private static async Task<IReadOnlyList<Hunk>> WorkingTreeHunksAsync(RepositoryContext context) =>
        (await DiffService.GetHunksAsync(context, FileSide.Index, FileSide.WorkingTree, "a.txt", null, WhitespaceMode.None, Token)).Hunks;

    private static async Task<IReadOnlyList<Hunk>> StagedHunksAsync(RepositoryContext context) =>
        (await DiffService.GetHunksAsync(context, new FileSide(FileSideKind.Revision, "HEAD"), FileSide.Index, "a.txt", null, WhitespaceMode.None, Token)).Hunks;

    private string Index() => _repository.Git("cat-file", "blob", ":a.txt") + "\n";

    private async Task<byte[]> IndexBytesAsync(string path) =>
        (await Runners.Create().RunAsync(new Burl.Core.Git.GitRequest(_repository.Path, "cat-file", "blob", ":" + path), Token)).StandardOutput.ToArray();
}
