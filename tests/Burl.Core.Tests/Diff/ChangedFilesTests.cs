using Burl.Core.Content;
using Burl.Core.Diff;
using Burl.Core.Parsing;
using Burl.Core.Repositories;
using Burl.Testing;

namespace Burl.Core.Tests.Diff;

/// <summary><see cref="DiffService.GetChangedFilesAsync"/> and its parser, against real git output.</summary>
public sealed class ChangedFilesTests : IAsyncDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly string _base;
    private RepositoryContext? _context;

    public ChangedFilesTests()
    {
        _repository.WriteFile("keep.txt", "keep\n");
        _repository.WriteFile("edit.txt", "one\n");
        _repository.WriteFile("gone.txt", "gone\n");
        _repository.WriteFile("docs/old name.md", string.Concat(Enumerable.Repeat("a long enough line for rename detection\n", 20)));
        _base = _repository.Commit("Base");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        if (_context is not null)
        {
            await _context.DisposeAsync();
        }

        _repository.Dispose();
    }

    [Fact]
    public async Task WorkingTreeAgainstARevision_ListsCommittedStagedAndUnstagedChanges()
    {
        _repository.WriteFile("edit.txt", "two\n");
        _repository.Commit("Edit");
        _repository.Git("mv", "docs/old name.md", "docs/new näme.md");
        _repository.DeleteFile("gone.txt");
        _repository.WriteFile("added.txt", "new\n");
        _repository.Git("add", "added.txt");
        _repository.WriteFile("untracked.txt", "not listed\n");

        var files = await ChangedAsync(new FileSide(FileSideKind.Revision, _base), FileSide.WorkingTree);

        files.ShouldBe(
            [
                new ChangedFile(ChangeType.Added, "added.txt"),
                new ChangedFile(ChangeType.Renamed, "docs/new näme.md", "docs/old name.md", 100),
                new ChangedFile(ChangeType.Modified, "edit.txt"),
                new ChangedFile(ChangeType.Deleted, "gone.txt"),
            ],
            ignoreOrder: true);
    }

    [Theory]
    [InlineData("HEAD", "worktree")]
    [InlineData("index", "worktree")]
    [InlineData("worktree", "HEAD")]
    [InlineData("worktree", "index")]
    public async Task WorkingTree_FilesWithOnlyAnotherTimeAreNotListed(string from, string to)
    {
        File.WriteAllBytes(_repository.FullPath("data.bin"), [0, 1, 2, 3]);
        _repository.Git("add", "data.bin");
        _repository.Commit("Binary");
        _repository.WriteFile("edit.txt", "two\n");
        foreach (var name in new[] { "data.bin", "keep.txt", "docs/old name.md" })
        {
            File.SetLastWriteTimeUtc(_repository.FullPath(name), new DateTime(2024, 1, 15, 9, 0, 0, DateTimeKind.Utc));
        }

        var files = await ChangedAsync(FileSide.Parse(from), FileSide.Parse(to));

        files.ShouldBe([new ChangedFile(ChangeType.Modified, "edit.txt")]);
    }

    [Fact]
    public async Task WorkingTreeAgainstARevision_ListsCommittedAndStagedChangesOfFilesWithAnotherTime()
    {
        _repository.WriteFile("edit.txt", "two\n");
        _repository.Commit("Edit");
        _repository.WriteFile("keep.txt", "staged\n").Git("add", "keep.txt");
        foreach (var name in new[] { "edit.txt", "keep.txt", "gone.txt" })
        {
            File.SetLastWriteTimeUtc(_repository.FullPath(name), new DateTime(2024, 1, 15, 9, 0, 0, DateTimeKind.Utc));
        }

        var files = await ChangedAsync(new FileSide(FileSideKind.Revision, _base), FileSide.WorkingTree);

        files.ShouldBe([new ChangedFile(ChangeType.Modified, "edit.txt"), new ChangedFile(ChangeType.Modified, "keep.txt")], ignoreOrder: true);
    }

    [Fact]
    public async Task Paths_LimitTheListToFilesAndDirectories()
    {
        _repository.WriteFile("edit.txt", "two\n");
        _repository.WriteFile("docs/old name.md", "changed\n");
        _repository.WriteFile("keep.txt", "changed\n");

        var files = await ChangedAsync(new FileSide(FileSideKind.Revision, "HEAD"), FileSide.WorkingTree, "docs", "edit.txt");

        files.Select(file => file.Path).ShouldBe(["docs/old name.md", "edit.txt"], ignoreOrder: true);
    }

    [Fact]
    public async Task ReversedSides_SwapAddedAndDeleted()
    {
        _repository.WriteFile("added.txt", "new\n");
        _repository.Git("add", "added.txt");

        var files = await ChangedAsync(FileSide.Index, new FileSide(FileSideKind.Revision, "HEAD"));

        files.ShouldBe([new ChangedFile(ChangeType.Deleted, "added.txt")]);
    }

    [Fact]
    public async Task Paths_AreValidated() =>
        await Should.ThrowAsync<InvalidRepositoryPathException>(
            () => ChangedAsync(new FileSide(FileSideKind.Revision, "HEAD"), FileSide.WorkingTree, "../outside"));

    [Fact]
    public void Parse_RejectsUnknownStatusesAndMissingPaths()
    {
        Should.Throw<GitOutputException>(() => NameStatusParser.Parse("X\0a.txt\0"u8)).Message.ShouldContain("'X'");
        Should.Throw<GitOutputException>(() => NameStatusParser.Parse("R100\0only-one\0"u8));
        Should.Throw<GitOutputException>(() => NameStatusParser.Parse("M\0a.txt"u8));
    }

    private async Task<IReadOnlyList<ChangedFile>> ChangedAsync(FileSide from, FileSide to, params string[] paths)
    {
        _context ??= await Infrastructure.Repositories.OpenAsync(_repository.Path);
        return await DiffService.GetChangedFilesAsync(_context, from, to, paths, Ct);
    }
}
