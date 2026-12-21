using Burl.Core.Parsing;
using Burl.Core.Worktrees;
using Burl.Testing;

namespace Burl.Core.Tests.Worktrees;

public sealed class WorktreeServiceTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly DirectoryInfo _linked = Directory.CreateTempSubdirectory("burl-worktrees-");

    public void Dispose()
    {
        _repository.Git("worktree", "prune");
        TestDirectory.Delete(_linked.FullName);
        _repository.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ListsTheMainWorktreeFirstAndTheLinkedOnesWithTheirState()
    {
        var head = CreateWorktrees(out var feature, out _, out _);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var worktrees = await WorktreeService.ListAsync(context, Token);

        worktrees.Count.ShouldBe(4);
        worktrees[0].ShouldBe(new Worktree(worktrees[0].Path, head, "refs/heads/main", true, false, false, false, null, false, true));
        Full(worktrees[0].Path).ShouldBe(TopLevel(_repository.Path));
        var linked = Full(Path.GetDirectoryName(TopLevel(feature))!);
        worktrees.Skip(1).Select(w => (Full(w.Path), w.Branch, w.IsDetached, w.IsLocked, w.LockReason, w.IsPrunable, w.IsMain, w.IsCurrent))
            .ShouldBe(
            [
                (Path.Combine(linked, "feature"), "refs/heads/feature", false, true, "on a USB drive", false, false, false),
                (Path.Combine(linked, "detached"), null, true, false, null, false, false, false),
                (Path.Combine(linked, "gone"), "refs/heads/gone", false, false, null, true, false, false),
            ],
            ignoreOrder: true);
    }

    [Fact]
    public async Task ALinkedWorktreeIsTheCurrentOneWhenItIsOpen()
    {
        CreateWorktrees(out var feature, out _, out _);
        await using var context = await Infrastructure.Repositories.OpenAsync(feature);

        var worktrees = await WorktreeService.ListAsync(context, Token);

        worktrees.Single(w => w.IsCurrent).Branch.ShouldBe("refs/heads/feature");
        worktrees[0].IsMain.ShouldBeTrue();
    }

    [Fact]
    public void ParsesTheLineOutputOfOlderGitLikeTheNulOutput()
    {
        CreateWorktrees(out _, out _, out _);
        var lines = System.Text.Encoding.UTF8.GetBytes(_repository.Git("worktree", "list", "--porcelain") + "\n\n");

        var parsed = WorktreeParser.Parse(lines, nulTerminated: false, _ => false);

        parsed.Count.ShouldBe(4);
        parsed.Count(w => w.IsLocked).ShouldBe(1);
        parsed[0].IsMain.ShouldBeTrue();
    }

    [Fact]
    public async Task ABareRepositoryListsItselfAsBare()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Initial");
        var bare = Path.Combine(_linked.FullName, "bare.git");
        _repository.Git("clone", "--quiet", "--bare", _repository.Path, bare);
        await using var context = await Infrastructure.Repositories.OpenAsync(bare);

        var worktree = (await WorktreeService.ListAsync(context, Token)).ShouldHaveSingleItem();

        worktree.IsBare.ShouldBeTrue();
        worktree.IsMain.ShouldBeTrue();
        worktree.IsCurrent.ShouldBeTrue();
        worktree.Head.ShouldBeNull();
        worktree.Branch.ShouldBeNull();
    }

    private string CreateWorktrees(out string feature, out string detached, out string gone)
    {
        _repository.WriteFile("a.txt", "a\n");
        var head = _repository.Commit("Initial");
        feature = Path.Combine(_linked.FullName, "feature");
        detached = Path.Combine(_linked.FullName, "detached");
        gone = Path.Combine(_linked.FullName, "gone");
        _repository.Git("worktree", "add", "--quiet", "-b", "feature", feature);
        _repository.Git("worktree", "lock", "--reason", "on a USB drive", feature);
        _repository.Git("worktree", "add", "--quiet", "--detach", detached);
        _repository.Git("worktree", "add", "--quiet", "-b", "gone", gone);
        TestDirectory.Delete(gone);
        return head;
    }

    private static string Full(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    /// <summary>The working tree as git names it, which on Windows may differ from a short (8.3) temporary path.</summary>
    private static string TopLevel(string directory) => Full(GitCli.Expect(directory, null, "rev-parse", "--show-toplevel"));
}
