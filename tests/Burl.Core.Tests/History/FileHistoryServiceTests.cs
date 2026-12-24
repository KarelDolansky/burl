using Burl.Core.Diff;
using Burl.Core.History;
using Burl.Core.Repositories;
using Burl.Testing;

namespace Burl.Core.Tests.History;

public sealed class FileHistoryServiceTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task FollowsTheFileAcrossARename()
    {
        _repository.WriteFile("src/util.ts", "export const a = 1;\nexport const b = 2;\nexport const c = 3;\n");
        var added = _repository.Commit("Add util");
        _repository.WriteFile("README.md", "readme\n");
        _repository.Commit("Add readme");
        _repository.Git("mv", "src/util.ts", "src/helpers.ts");
        _repository.WriteFile("src/helpers.ts", "export const a = 1;\nexport const b = 20;\nexport const c = 3;\n");
        var renamed = _repository.Commit("Rename util to helpers");
        _repository.WriteFile("src/helpers.ts", "export const a = 10;\nexport const b = 20;\nexport const c = 3;\n");
        var changed = _repository.Commit("Change a");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var page = await FileHistoryService.GetFileHistoryAsync(context, "HEAD", "src/helpers.ts", 0, 100, Token);

        page.Commit.ShouldBe(changed);
        page.Path.ShouldBe("src/helpers.ts");
        page.HasMore.ShouldBeFalse();
        page.Revisions.Select(revision => (revision.Commit.Id, revision.Change, revision.Path, revision.PreviousPath)).ShouldBe(
        [
            (changed, ChangeType.Modified, "src/helpers.ts", null),
            (renamed, ChangeType.Renamed, "src/helpers.ts", "src/util.ts"),
            (added, ChangeType.Added, "src/util.ts", null),
        ]);
        page.Revisions[1].Commit.Subject.ShouldBe("Rename util to helpers");
        page.Revisions.Select(revision => revision.Commit.Id).ShouldBe(GitLog("--follow", "HEAD", "--", "src/helpers.ts"));
    }

    [Fact]
    public async Task PagesTheHistory()
    {
        var commits = Enumerable.Range(1, 5).Select(index =>
        {
            _repository.WriteFile("a.txt", $"version {index}\n");
            return _repository.Commit($"Version {index}");
        }).Reverse().ToList();
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var first = await FileHistoryService.GetFileHistoryAsync(context, "HEAD", "a.txt", 0, 2, Token);
        var last = await FileHistoryService.GetFileHistoryAsync(context, "HEAD", "a.txt", 2, 3, Token);

        first.Revisions.Select(revision => revision.Commit.Id).ShouldBe(commits.Take(2));
        first.HasMore.ShouldBeTrue();
        last.Revisions.Select(revision => revision.Commit.Id).ShouldBe(commits.Skip(2));
        last.HasMore.ShouldBeFalse();
    }

    [Fact]
    public async Task PagesOnlyTheCommitsOfTheFile()
    {
        var commits = Enumerable.Range(1, 5).Select(index =>
        {
            _repository.WriteFile("a.txt", $"version {index}\n");
            var commit = _repository.Commit($"Version {index}");
            _repository.WriteFile("other.txt", $"other {index}\n");
            _repository.Commit($"Other {index}");
            return commit;
        }).Reverse().ToList();
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var files = await FileHistoryService.GetFileHistoryAsync(context, "HEAD", "a.txt", 2, 2, Token);
        var lines = await FileHistoryService.GetLineHistoryAsync(context, "HEAD", "a.txt", 1, 1, 2, 2, Token);

        files.Revisions.Select(revision => revision.Commit.Id).ShouldBe(commits.Skip(2).Take(2));
        files.HasMore.ShouldBeTrue();
        lines.Commits.Select(commit => commit.Id).ShouldBe(commits.Skip(2).Take(2));
        lines.HasMore.ShouldBeTrue();
    }

    [Fact]
    public async Task ListsTheCommitsOfAMergedBranchButNotTheMerge()
    {
        _repository.WriteFile("a.txt", "one\n");
        var added = _repository.Commit("Add a");
        _repository.Git("switch", "--quiet", "--create", "side");
        _repository.WriteFile("a.txt", "one\ntwo\n");
        var side = _repository.Commit("Change a on side");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("b.txt", "b\n");
        _repository.Commit("Add b");
        _repository.Git("merge", "--quiet", "--no-ff", "--no-edit", "side");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var page = await FileHistoryService.GetFileHistoryAsync(context, "HEAD", "a.txt", 0, 100, Token);

        page.Revisions.Select(revision => revision.Commit.Id).ShouldBe([side, added]);
        page.Revisions.Select(revision => revision.Commit.Id).ShouldBe(GitLog("--follow", "HEAD", "--", "a.txt"));
    }

    [Theory]
    [InlineData("a \"quoted\" name.txt")]
    [InlineData("tab\there.txt")]
    [InlineData("žluťoučký kůň.txt")]
    public async Task ReadsPathsThatGitQuotes(string path)
    {
        _repository.WriteFile("blob.tmp", "line\n");
        var blob = _repository.Git("hash-object", "-w", "blob.tmp");
        _repository.DeleteFile("blob.tmp");
        _repository.Git("-c", "core.protectNTFS=false", "update-index", "--add", "--cacheinfo", $"100644,{blob},{path}");
        _repository.Git("-c", "core.protectNTFS=false", "commit", "--quiet", "-m", "Add a file with an unusual name");
        var added = _repository.Git("rev-parse", "HEAD");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var files = await FileHistoryService.GetFileHistoryAsync(context, "HEAD", path, 0, 100, Token);
        var lines = await FileHistoryService.GetLineHistoryAsync(context, "HEAD", path, 1, 1, 0, 100, Token);

        files.Revisions.ShouldHaveSingleItem().Path.ShouldBe(path);
        files.Revisions[0].Commit.Id.ShouldBe(added);
        lines.Commits.ShouldHaveSingleItem().Id.ShouldBe(added);
    }

    [Fact]
    public async Task LineHistoryListsTheCommitsThatGitLogLLists()
    {
        const string Tail = "g\nh\ni\nj\nk\nl\n";
        _repository.WriteFile("src/util.ts", "a\nb\nc\nd\ne\nf\n" + Tail);
        _repository.Commit("Add util");
        _repository.WriteFile("src/util.ts", "a\nB\nc\nd\ne\nf\n" + Tail);
        _repository.Commit("Change b");
        _repository.WriteFile("src/util.ts", "a\nB\nc\nd\nE\nf\n" + Tail);
        _repository.Commit("Change e");
        _repository.WriteFile("src/util.ts", "header\na\nB\nc\nd\nE\nf\n" + Tail);
        _repository.Commit("Add a header");
        _repository.Git("mv", "src/util.ts", "src/helpers.ts");
        _repository.WriteFile("src/helpers.ts", "header\na\nBB\nc\nd\nE\nf\n" + Tail);
        _repository.Commit("Rename util to helpers");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var page = await FileHistoryService.GetLineHistoryAsync(context, "HEAD", "src/helpers.ts", 2, 4, 0, 100, Token);

        page.Path.ShouldBe("src/helpers.ts");
        (page.StartLine, page.EndLine).ShouldBe((2, 4));
        page.HasMore.ShouldBeFalse();
        page.Commits.Select(commit => commit.Subject).ShouldBe(["Rename util to helpers", "Change b", "Add util"]);
        page.Commits.Select(commit => commit.Id).ShouldBe(GitLog("-s", "-L2,4:src/helpers.ts", "HEAD"));
    }

    [Fact]
    public async Task LineDiffShowsHowEachCommitChangedTheRange()
    {
        const string Tail = "g\nh\ni\nj\nk\nl\n";
        _repository.WriteFile("src/util.ts", "a\nb\nc\nd\ne\nf\n" + Tail);
        var added = _repository.Commit("Add util");
        _repository.WriteFile("src/util.ts", "a\nB\nc\nd\ne\nf\n" + Tail);
        var changed = _repository.Commit("Change b");
        _repository.Git("mv", "src/util.ts", "src/helpers.ts");
        _repository.WriteFile("src/helpers.ts", "header\na\nB\nc\nd\ne\nf\n" + Tail);
        _repository.Commit("Rename util to helpers and add a header");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var change = await FileHistoryService.GetLineDiffAsync(context, "HEAD", "src/helpers.ts", 3, 3, changed, Token);
        var addition = await FileHistoryService.GetLineDiffAsync(context, "HEAD", "src/helpers.ts", 3, 3, added, Token);

        change.Commit.ShouldBe(changed);
        var hunk = change.Hunks.ShouldHaveSingleItem();
        (hunk.OldStart, hunk.OldCount, hunk.NewStart, hunk.NewCount).ShouldBe((2, 1, 2, 1));
        hunk.Lines.ShouldBe([new PatchLine(PatchLineKind.Deleted, "b", 2, null), new PatchLine(PatchLineKind.Added, "B", null, 2)]);
        addition.Hunks.ShouldHaveSingleItem().Lines.ShouldBe([new PatchLine(PatchLineKind.Added, "b", null, 2)]);
    }

    [Fact]
    public async Task LineDiffRefusesACommitOutsideTheHistoryOfTheLines()
    {
        _repository.WriteFile("a.txt", "one\ntwo\n");
        _repository.Commit("Add a");
        _repository.WriteFile("b.txt", "b\n");
        var unrelated = _repository.Commit("Add b");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<ArgumentException>(() => FileHistoryService.GetLineDiffAsync(context, "HEAD", "a.txt", 1, 1, unrelated, Token));
        await Should.ThrowAsync<ArgumentException>(() => FileHistoryService.GetLineDiffAsync(context, "HEAD", "a.txt", 1, 1, "HEAD", Token));
    }

    [Fact]
    public async Task LineHistoryPages()
    {
        var commits = Enumerable.Range(1, 4).Select(index =>
        {
            _repository.WriteFile("a.txt", $"line {index}\n");
            return _repository.Commit($"Version {index}");
        }).Reverse().ToList();
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var first = await FileHistoryService.GetLineHistoryAsync(context, "HEAD", "a.txt", 1, 1, 0, 3, Token);
        var last = await FileHistoryService.GetLineHistoryAsync(context, "HEAD", "a.txt", 1, 1, 3, 3, Token);

        first.Commits.Select(commit => commit.Id).ShouldBe(commits.Take(3));
        first.HasMore.ShouldBeTrue();
        last.Commits.Select(commit => commit.Id).ShouldBe(commits.Skip(3));
        last.HasMore.ShouldBeFalse();
    }

    [Theory]
    [InlineData("one\ntwo\n")]
    [InlineData("one\ntwo")]
    public async Task LineHistoryClampsTheEndAndRefusesAStartPastTheLastLine(string content)
    {
        _repository.WriteFile("a.txt", content);
        _repository.Commit("Add a");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var clamped = await FileHistoryService.GetLineHistoryAsync(context, "HEAD", "a.txt", 2, 50, 0, 100, Token);

        clamped.EndLine.ShouldBe(2);
        clamped.Commits.ShouldHaveSingleItem();
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => FileHistoryService.GetLineHistoryAsync(context, "HEAD", "a.txt", 3, 3, 0, 100, Token));
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => FileHistoryService.GetLineHistoryAsync(context, "HEAD", "a.txt", 0, 1, 0, 100, Token));
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => FileHistoryService.GetLineHistoryAsync(context, "HEAD", "a.txt", 2, 1, 0, 100, Token));
    }

    [Fact]
    public async Task ResolvesALineRangeAtTheCommitOfTheRevision()
    {
        _repository.WriteFile("src/a.txt", "one\ntwo\nthree\n");
        var first = _repository.Commit("Add a");
        _repository.WriteFile("src/a.txt", "one\n");
        _repository.Commit("Shorten a");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var range = await FileHistoryService.ResolveLineRangeAsync(context, "HEAD~1", "src/a.txt", 2, 9, Token);

        range.File.Commit.ShouldBe(first);
        range.File.Entry.Path.ShouldBe("src/a.txt");
        (range.StartLine, range.EndLine).ShouldBe((2, 3));
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => FileHistoryService.ResolveLineRangeAsync(context, "HEAD", "src/a.txt", 2, 2, Token));
    }

    [Fact]
    public async Task RefusesWhatIsNotAFileAndPagesOutOfBounds()
    {
        _repository.WriteFile("src/app.ts", "app\n");
        _repository.Commit("Initial");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<PathNotFoundException>(() => FileHistoryService.GetFileHistoryAsync(context, "HEAD", "src", 0, 100, Token));
        await Should.ThrowAsync<PathNotFoundException>(() => FileHistoryService.GetLineHistoryAsync(context, "HEAD", "src/missing.ts", 1, 1, 0, 100, Token));
        await Should.ThrowAsync<RevisionNotFoundException>(() => FileHistoryService.GetFileHistoryAsync(context, "no-such-branch", "src/app.ts", 0, 100, Token));
        await Should.ThrowAsync<InvalidRepositoryPathException>(() => FileHistoryService.GetFileHistoryAsync(context, "HEAD", "../outside.txt", 0, 100, Token));
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => FileHistoryService.GetFileHistoryAsync(context, "HEAD", "src/app.ts", -1, 100, Token));
        await Should.ThrowAsync<ArgumentOutOfRangeException>(() => FileHistoryService.GetFileHistoryAsync(context, "HEAD", "src/app.ts", 0, LogQuery.MaxTake + 1, Token));
    }

    private string[] GitLog(params string[] arguments) =>
        _repository.Git(["log", "--format=%H", .. arguments]).Split('\n', StringSplitOptions.RemoveEmptyEntries);
}
