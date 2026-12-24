using System.Security.Cryptography;
using System.Text;
using Burl.Core.Content;
using Burl.Core.Diff;
using Burl.Core.Git;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Storage;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Trust;
using Burl.Testing;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Burl.Core.Tests.Diff;

/// <summary>git-lfs is not needed: it only stores the objects and writes the pointers, which the tests do.</summary>
public sealed class ShownDiffServiceTests : IDisposable
{
    private static readonly FileSide Head = new(FileSideKind.Revision, "HEAD");
    private static readonly FileSide Parent = new(FileSideKind.Revision, "HEAD~1");

    private readonly TestRepository _repository = TestRepository.Create();
    private readonly SessionTempDirectory _temp = new();
    private readonly ShownDiffService _service;

    public ShownDiffServiceTests()
    {
        _service = new ShownDiffService(
            new FileContentReader(Options.Create(new ContentOptions { MaxInlineBytes = 4096 }), Options.Create(new GitOptions())),
            Runners.Create(),
            _temp);
        _repository.WriteFile(".gitattributes", "*.csv filter=lfs diff=lfs merge=lfs -text\n*.nb filter=strip\n");
        _repository.Commit("Attributes");
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _temp.Dispose();
        _repository.Dispose();
    }

    [Fact]
    public async Task GetHunksAsync_ComparesTheObjectsOfGitLfs()
    {
        CommitPointer("data.csv", Numbered(30));
        CommitPointer("data.csv", Numbered(30).Replace("line 20\n", "changed\ninserted\n", StringComparison.Ordinal));
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var hunks = await GetHunksAsync(context, Parent, Head, "data.csv");

        ShouldBe(hunks, new FileHunks([new Hunk(20, 1, 20, 2)], IsBinary: false, IsConverted: true));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetHunksAsync_ComparesAWorkingTreeFileWithTheObjectOfGitLfs(bool trusted)
    {
        CommitPointer("data.csv", Numbered(30));
        var edited = Numbered(30).Replace("line 7\n", "seven\n", StringComparison.Ordinal);
        _repository.WriteFile(".git/pointer", Pointer(edited)).Git("config", "filter.lfs.clean", "cat .git/pointer");
        _repository.WriteFile("data.csv", edited);
        await using var context = await OpenAsync(trusted);

        var hunks = await GetHunksAsync(context, FileSide.Index, FileSide.WorkingTree, "data.csv");
        var reversed = await GetHunksAsync(context, FileSide.WorkingTree, FileSide.Index, "data.csv");

        hunks.Hunks.ShouldBe([new Hunk(7, 1, 7, 1)]);
        hunks.IsConverted.ShouldBeTrue();
        reversed.Hunks.ShouldBe([new Hunk(7, 1, 7, 1)]);
    }

    [Fact]
    public async Task GetHunksAsync_ComparesAFileThatMovesIntoGitLfs()
    {
        _repository.WriteFile("data.csv", Numbered(5));
        _repository.Commit("Plain");
        CommitPointer("data.csv", Numbered(6));
        CommitPointer("added.csv", "one\r\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await GetHunksAsync(context, new FileSide(FileSideKind.Revision, "HEAD~2"), Head, "data.csv")).Hunks.ShouldBe([new Hunk(5, 0, 6, 1)]);
        (await GetHunksAsync(context, Parent, Head, "added.csv")).Hunks.ShouldBe([new Hunk(0, 0, 1, 1)]);
    }

    [Fact]
    public async Task GetHunksAsync_NamesTheLineEndingsOfTheObjects()
    {
        CommitPointer("data.csv", "one\ntwo\n");
        CommitPointer("data.csv", "one\r\ntwo\r\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        ShouldBe(
            await GetHunksAsync(context, Parent, Head, "data.csv"),
            new FileHunks([], IsBinary: false, LineEndings: new LineEndingChange(LineEndingStyle.Lf, LineEndingStyle.CrLf, Only: true), IsConverted: true));
    }

    [Fact]
    public async Task GetHunksAsync_HasNoneForObjectsThatAreNotShownAsText()
    {
        CommitPointer("data.csv", "\0\0");
        CommitPointer("data.csv", "\0\0\0");
        CommitPointer("large.csv", Numbered(1000));
        CommitPointer("large.csv", Numbered(1001));
        CommitPointer("missing.csv", "one\n", store: false);
        CommitPointer("missing.csv", "two\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        foreach (var (path, old) in new[] { ("data.csv", "HEAD~5"), ("large.csv", "HEAD~3"), ("missing.csv", "HEAD~1") })
        {
            var hunks = await GetHunksAsync(context, new FileSide(FileSideKind.Revision, old), Head, path);
            hunks.Hunks.ShouldBeEmpty();
            hunks.IsBinary.ShouldBeTrue();
        }

        (await GetHunksAsync(context, new FileSide(FileSideKind.Revision, "HEAD~3"), Head, "large.csv", full: true)).Hunks.ShouldBe([new Hunk(1000, 0, 1001, 1)]);
    }

    [Fact]
    public async Task GetHunksAsync_ComparesWhatIsOnDiskWhenAFilterRemovesLines()
    {
        _repository.Git("config", "filter.strip.clean", "sed /^OUT/d");
        _repository.WriteFile("a.nb", Numbered(9)).WriteFile("b.nb", Numbered(9));
        _repository.Commit("Notebooks");
        _repository.WriteFile("a.nb", "OUT 1\nOUT 2\n" + Numbered(9).Replace("line 5\n", "five\n", StringComparison.Ordinal));
        _repository.WriteFile("b.nb", Numbered(9).Replace("line 5\n", "five\n", StringComparison.Ordinal));
        await using var context = await OpenAsync(trusted: true);

        var shifted = await GetHunksAsync(context, FileSide.Index, FileSide.WorkingTree, "a.nb");
        var same = await GetHunksAsync(context, FileSide.Index, FileSide.WorkingTree, "b.nb");

        ShouldBe(shifted, new FileHunks([new Hunk(0, 0, 1, 2), new Hunk(5, 1, 7, 1)], IsBinary: false, IsConverted: true));
        ShouldBe(same, new FileHunks([new Hunk(5, 1, 5, 1)], IsBinary: false));
    }

    [Fact]
    public async Task GetHunksAsync_TakesAFileThatMentionsAPointerAsItIs()
    {
        var text = $"A pointer looks like this:\n{Pointer("one\n")}";
        _repository.WriteFile("notes.txt", text);
        _repository.Commit("Notes");
        _repository.WriteFile("notes.txt", text.Replace("looks", "looked", StringComparison.Ordinal) + Pointer("two\n"));
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var hunks = await GetHunksAsync(context, FileSide.Index, FileSide.WorkingTree, "notes.txt");

        ShouldBe(hunks, new FileHunks([new Hunk(1, 1, 1, 1), new Hunk(4, 0, 5, 3)], IsBinary: false));
    }

    [Fact]
    public async Task StageLinesAsync_RefusesLinesOfAPointer()
    {
        CommitPointer("data.csv", "one\n");
        _repository.WriteFile("data.csv", Pointer("two\n"));
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var hunks = (await DiffService.GetHunksAsync(context, FileSide.Index, FileSide.WorkingTree, "data.csv", null, WhitespaceMode.None, Token)).Hunks;

        await Should.ThrowAsync<ArgumentException>(() =>
            LineStagingService.StageLinesAsync(Writers.Create(), context, "data.csv", new LineSelection(hunks, [2], [2]), Token));

        _repository.Git("diff", "--cached", "--name-only").ShouldBeEmpty();
    }

    private static void ShouldBe(FileHunks actual, FileHunks expected)
    {
        actual.Hunks.ShouldBe(expected.Hunks);
        actual.ShouldBe(expected with { Hunks = actual.Hunks });
    }

    private static string Numbered(int count) => string.Concat(Enumerable.Range(1, count).Select(number => $"line {number}\n"));

    private static string Pointer(string content) =>
        $"version https://git-lfs.github.com/spec/v1\noid sha256:{Oid(content)}\nsize {Encoding.UTF8.GetByteCount(content)}\n";

    private static string Oid(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private void CommitPointer(string path, string content, bool store = true)
    {
        var oid = Oid(content);
        if (store)
        {
            _repository.WriteFile($".git/lfs/objects/{oid[..2]}/{oid[2..4]}/{oid}", content);
        }

        _repository.WriteFile(path, Pointer(content));
        _repository.Commit($"Change {path}");
    }

    private Task<RepositoryContext> OpenAsync(bool trusted)
    {
        var store = Substitute.For<IRepositoryTrustStore>();
        store.IsTrustedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(trusted);
        return Infrastructure.Repositories.CreateOpener(store).OpenAsync(_repository.Path, Token);
    }

    private Task<FileHunks> GetHunksAsync(RepositoryContext context, FileSide from, FileSide to, string path, bool full = false) =>
        _service.GetHunksAsync(context, from, to, path, oldPath: null, WhitespaceMode.None, full, Token);
}
