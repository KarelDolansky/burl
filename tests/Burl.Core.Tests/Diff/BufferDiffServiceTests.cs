using Burl.Core.Content;
using Burl.Core.Diff;
using Burl.Core.Git;
using Burl.Core.Repositories;
using Burl.Core.Storage;
using Burl.Testing;
using Microsoft.Extensions.Options;

namespace Burl.Core.Tests.Diff;

public sealed class BufferDiffServiceTests : IAsyncLifetime
{
    private const string Original = "alpha\nbeta\ngamma\ndelta\nepsilon\nzeta\neta\ntheta\n";

    private readonly TestRepository _repository = TestRepository.Create();
    private readonly SessionTempDirectory _temp = new();
    private readonly BufferDiffService _service;
    private RepositoryContext _context = null!;

    public BufferDiffServiceTests()
    {
        _service = new BufferDiffService(new FileContentReader(Options.Create(new ContentOptions()), Options.Create(new GitOptions())), _temp);
    }

    public async ValueTask InitializeAsync()
    {
        _repository.WriteFile("a.txt", Original).WriteFile("image.bin", [0, 1, 2, 0]);
        _repository.Commit("Initial");
        _context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
    }

    public async ValueTask DisposeAsync()
    {
        await _context.DisposeAsync();
        _temp.Dispose();
        _repository.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("alpha\nBETA\ngamma\ndelta\nepsilon\nzeta\neta\ntheta\n", WhitespaceMode.None)]
    [InlineData("new first\nalpha\ngamma\ndelta\ninserted\nepsilon\nzeta\neta\ntheta\nlast\n", WhitespaceMode.None)]
    [InlineData("alpha\nbeta  \ngamma\n\n\ndelta\nepsilon\n  zeta\neta\ntheta", WhitespaceMode.IgnoreAll)]
    [InlineData("alpha\nbeta  \ngamma\n\n\ndelta\nepsilon\n  zeta\neta\ntheta", WhitespaceMode.IgnoreAllAndBlankLines)]
    [InlineData("alpha\nbeta  \ngamma\ndelta\nepsilon\nzeta\neta\ntheta\n", WhitespaceMode.IgnoreAtLineEnd)]
    [InlineData("", WhitespaceMode.None)]
    public async Task MatchesGitDiffOfTheSavedFile(string buffer, WhitespaceMode whitespace)
    {
        var hunks = await _service.GetHunksAsync(_context, new BufferDiffRequest(FileSide.Index, "a.txt", null, buffer, whitespace, null), Token);

        _repository.WriteFile("a.txt", buffer);
        var saved = await DiffService.GetHunksAsync(_context, FileSide.Index, FileSide.WorkingTree, "a.txt", null, whitespace, Token);
        hunks.ShouldBe(saved, new FileHunksComparer());
    }

    [Fact]
    public async Task IgnoresTheBuffersLineBreakStyle()
    {
        var lf = await _service.GetHunksAsync(_context, new BufferDiffRequest(FileSide.Parse("HEAD"), "a.txt", null, Original.Replace("beta", "b"), WhitespaceMode.None, null), Token);
        var crlf = await _service.GetHunksAsync(_context, new BufferDiffRequest(FileSide.Parse("HEAD"), "a.txt", null, Original.Replace("beta", "b").Replace("\n", "\r\n"), WhitespaceMode.None, null), Token);

        crlf.Hunks.ShouldBe(lf.Hunks);
        lf.Hunks.ShouldBe([new Hunk(2, 1, 2, 1)]);
    }

    [Fact]
    public async Task ComparesWithTheOldPathOfARenameAndWithNothingForANewFile()
    {
        var renamed = await _service.GetHunksAsync(_context, new BufferDiffRequest(FileSide.Index, "b.txt", "a.txt", Original + "omega\n", WhitespaceMode.None, null), Token);
        var added = await _service.GetHunksAsync(_context, new BufferDiffRequest(FileSide.Index, "new.txt", null, "one\ntwo\n", WhitespaceMode.None, null), Token);

        renamed.Hunks.ShouldBe([new Hunk(8, 0, 9, 1)]);
        added.Hunks.ShouldBe([new Hunk(0, 0, 1, 2)]);
    }

    [Theory]
    [InlineData("alpha\nBETA\ngamma\ndelta\nepsilon\nzeta\neta\ntheta\n", WhitespaceMode.None)]
    [InlineData("alpha\nbeta  \ngamma\n\n\ndelta\nepsilon\n  zeta\neta\ntheta", WhitespaceMode.IgnoreAllAndBlankLines)]
    [InlineData("", WhitespaceMode.None)]
    public async Task ComparesTwoTextsLikeGitDiffOfTheFiles(string newText, WhitespaceMode whitespace)
    {
        var hunks = await _service.GetHunksAsync(_context, new TextDiffRequest(Original.Replace("\n", "\r\n"), newText, whitespace), Token);

        _repository.WriteFile("a.txt", newText);
        var saved = await DiffService.GetHunksAsync(_context, FileSide.Index, FileSide.WorkingTree, "a.txt", null, whitespace, Token);
        hunks.ShouldBe(saved, new FileHunksComparer());
    }

    [Fact]
    public async Task RefusesTheWorkingTreeAndBinaryOldSides()
    {
        await Should.ThrowAsync<ArgumentException>(() =>
            _service.GetHunksAsync(_context, new BufferDiffRequest(FileSide.WorkingTree, "a.txt", null, "x", WhitespaceMode.None, null), Token));
        await Should.ThrowAsync<ArgumentException>(() =>
            _service.GetHunksAsync(_context, new BufferDiffRequest(FileSide.Index, "image.bin", null, "x", WhitespaceMode.None, null), Token));
        await Should.ThrowAsync<InvalidRepositoryPathException>(() =>
            _service.GetHunksAsync(_context, new BufferDiffRequest(FileSide.Index, "../a.txt", null, "x", WhitespaceMode.None, null), Token));
    }

    [Fact]
    public async Task LeavesNoFilesBehindAndNeverTouchesTheRepository()
    {
        var before = Snapshot(_repository.GitDirectory);

        await _service.GetHunksAsync(_context, new BufferDiffRequest(FileSide.Index, "a.txt", null, "changed\n", WhitespaceMode.None, null), Token);
        await _service.GetHunksAsync(_context, new TextDiffRequest("one\n", "two\n", WhitespaceMode.None), Token);

        Snapshot(_repository.GitDirectory).ShouldBe(before);
        using var scratch = _temp.CreateScratch();
        Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(scratch.Path)!).ShouldBe([scratch.Path]);
    }

    internal static Dictionary<string, string> Snapshot(string directory) =>
        Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .ToDictionary(file => Path.GetRelativePath(directory, file), file => ContentHash.Of(File.ReadAllBytes(file)));

    private sealed class FileHunksComparer : IEqualityComparer<FileHunks>
    {
        public bool Equals(FileHunks? x, FileHunks? y) =>
            x is not null && y is not null && x.IsBinary == y.IsBinary && x.Hunks.SequenceEqual(y.Hunks);

        public int GetHashCode(FileHunks obj) => obj.Hunks.Count;
    }
}
