using Burl.Core.Files;
using Burl.Core.Repositories;
using Burl.Testing;

namespace Burl.Core.Tests.Files;

public sealed class TreeServiceTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ListsTheTopDirectoriesFirstThenFilesByName()
    {
        _repository.WriteFile("b.txt", "bee\n").WriteFile("A.md", "a\n").WriteFile("src/app.ts", "app\n").WriteFile("docs/guide.md", "guide\n");
        var commit = _repository.Commit("Initial");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var listing = await TreeService.ListAsync(context, null, null, Token);

        listing.Commit.ShouldBe(commit);
        listing.Path.ShouldBe(string.Empty);
        listing.Entries.Select(entry => entry.Path).ShouldBe(["docs", "src", "A.md", "b.txt"]);
        var file = listing.Entries.Single(entry => entry.Path == "b.txt");
        file.Kind.ShouldBe(TreeEntryKind.File);
        file.Size.ShouldBe(4);
        file.ObjectId.ShouldBe(_repository.Git("rev-parse", "HEAD:b.txt"));
        listing.Entries.Single(entry => entry.Path == "src").ShouldBe(
            new TreeEntry("src", "src", TreeEntryKind.Directory, _repository.Git("rev-parse", "HEAD:src"), null));
    }

    [Fact]
    public async Task ListsOneDirectoryAtAnyRevisionWithItsKinds()
    {
        _repository.WriteFile("src/old.ts", "old\n").WriteFile("src/naïve name.ts", "x\n").WriteFile("src/deep/inner.ts", "in\n");
        var first = _repository.Commit("Initial");
        _repository.Git("update-index", "--chmod=+x", "src/old.ts");
        AddIndexEntry("120000", HashObject("old.ts"), "src/link");
        AddIndexEntry("160000", first, "src/module");
        _repository.Git("commit", "--quiet", "-m", "Kinds");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var now = await TreeService.ListAsync(context, "HEAD", "src/", Token);
        var before = await TreeService.ListAsync(context, first[..10], "src", Token);

        now.Path.ShouldBe("src");
        now.Entries.Select(entry => (entry.Name, entry.Path, entry.Kind)).ShouldBe([
            ("deep", "src/deep", TreeEntryKind.Directory),
            ("link", "src/link", TreeEntryKind.Symlink),
            ("module", "src/module", TreeEntryKind.Submodule),
            ("naïve name.ts", "src/naïve name.ts", TreeEntryKind.File),
            ("old.ts", "src/old.ts", TreeEntryKind.Executable),
        ]);
        now.Entries.Single(entry => entry.Kind == TreeEntryKind.Submodule).Size.ShouldBeNull();
        before.Commit.ShouldBe(first);
        before.Entries.Select(entry => entry.Name).ShouldBe(["deep", "naïve name.ts", "old.ts"]);
    }

    [Fact]
    public async Task ReportsWhatDoesNotExist()
    {
        _repository.WriteFile("src/app.ts", "app\n");
        _repository.Commit("Initial");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<PathNotFoundException>(() => TreeService.ListAsync(context, null, "missing", Token));
        await Should.ThrowAsync<PathNotFoundException>(() => TreeService.ListAsync(context, null, "src/app.ts", Token));
        await Should.ThrowAsync<RevisionNotFoundException>(() => TreeService.ListAsync(context, "no-such-branch", null, Token));
        await Should.ThrowAsync<InvalidRepositoryPathException>(() => TreeService.ListAsync(context, null, "../outside", Token));
    }

    [Fact]
    public async Task AnUnbornHeadHasAnEmptyTree()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var listing = await TreeService.ListAsync(context, null, null, Token);

        listing.ShouldBe(new TreeListing(null, string.Empty, []), new TreeListingComparer());
    }

    private string HashObject(string content)
    {
        _repository.WriteFile("blob.tmp", content);
        var id = _repository.Git("hash-object", "-w", "blob.tmp");
        _repository.DeleteFile("blob.tmp");
        return id;
    }

    private void AddIndexEntry(string mode, string id, string path) =>
        _repository.Git("update-index", "--add", "--cacheinfo", $"{mode},{id},{path}");

    private sealed class TreeListingComparer : IEqualityComparer<TreeListing?>
    {
        public bool Equals(TreeListing? x, TreeListing? y) =>
            x is not null && y is not null && x.Commit == y.Commit && x.Path == y.Path && x.Entries.SequenceEqual(y.Entries);

        public int GetHashCode(TreeListing? obj) => obj?.Path.GetHashCode(StringComparison.Ordinal) ?? 0;
    }
}
