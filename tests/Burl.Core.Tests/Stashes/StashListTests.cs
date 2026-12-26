using Burl.Core.Git;
using Burl.Core.Stashes;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.Stashes;

/// <summary>Another program changes the list of stashes while a write deletes one of them.</summary>
public sealed class StashListTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly string _older;
    private readonly string _newer;

    public StashListTests()
    {
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        _repository.WriteFile("a.txt", "a\n").WriteFile("b.txt", "b\n").WriteFile("c.txt", "c\n").Commit("First");
        _older = Stash("a.txt", "older");
        _newer = Stash("b.txt", "newer");
    }

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ANewStash_IsKeptAndTheChosenOneDeleted(bool newest)
    {
        string? made = null;
        using var runner = Meanwhile(IsLookAtList, times: 1, () => made = Stash("c.txt", "of the terminal"));

        await DropAsync(runner, newest ? _newer : _older);

        List().ShouldBe([$"{made} On main: of the terminal", newest ? $"{_older} On main: older" : $"{_newer} On main: newer"], ignoreOrder: true);
    }

    [Fact]
    public async Task ANewStash_IsKeptWhenAnotherOneIsApplied()
    {
        string? made = null;
        using var runner = Meanwhile(request => request.Arguments is ["stash", "apply", ..], times: 1, () => made = StoreNew("one\nmore"));

        await ApplyAsync(runner, _newer);

        List().ShouldBe([$"{made} one more", $"{_older} On main: older"]);
        _repository.Git("status", "--porcelain").ShouldBe(" M b.txt");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStashThatWasDeletedMeanwhile_TakesNoOtherWithIt(bool pop)
    {
        using var runner = Meanwhile(IsLookAtList, times: pop ? 2 : 1, () =>
        {
            if (!pop || _repository.Git("status", "--porcelain").Length > 0)
            {
                _repository.Git("stash", "drop", "--quiet");
            }
        });

        await (pop ? ApplyAsync(runner, _newer) : DropAsync(runner, _newer));

        List().ShouldBe([$"{_older} On main: older"]);
    }

    [Fact]
    public async Task AStashThatIsGoneWhenItsChangesAreApplied_IsNoFailure()
    {
        using var runner = Meanwhile(request => request.Arguments is ["stash", "apply", ..], times: 1, () => _repository.Git("stash", "drop", "--quiet"));

        await ApplyAsync(runner, _newer);

        List().ShouldBe([$"{_older} On main: older"]);
        _repository.Git("status", "--porcelain").ShouldBe(" M b.txt");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AListThatChangesAllTheTime_KeepsEveryStash(bool pop)
    {
        var made = new List<string>();
        var isApplied = !pop;
        using var runner = Meanwhile(
            request =>
            {
                isApplied |= request.Arguments is ["stash", "apply", ..];
                return isApplied && IsLookAtList(request);
            },
            times: int.MaxValue,
            () => made.Add(StoreNew($"new {made.Count}")));

        var failure = await Should.ThrowAsync<StashNotDroppedException>(() => pop ? ApplyAsync(runner, _newer) : DropAsync(runner, _newer));

        failure.Message.ShouldContain("Try again when it has finished.");
        failure.Message.StartsWith("The changes of the stash are in the working tree", StringComparison.Ordinal).ShouldBe(pop);
        List().Select(line => line.Split(' ')[0]).ShouldBe([.. made, _older, _newer], ignoreOrder: true);
    }

    [Fact]
    public async Task AStashThatGitDeletedWithoutSayingSo_GoesBack()
    {
        using var runner = Meanwhile(request => request.Arguments is ["stash", "drop", ..], times: 1, () =>
        {
            _repository.Git("stash", "drop", "--quiet");
            Store(_older, "On main: older");
        });

        await DropAsync(runner, _older);

        List().ShouldBe([$"{_newer} On main: newer"]);
    }

    [Fact]
    public async Task AStashThatCannotGoBack_IsReported()
    {
        using var runner = Meanwhile(request => request.Arguments is ["stash", "drop", ..], times: 1, () => Store(_newer, "On main: newer"));

        var failure = await Should.ThrowAsync<StashNotDroppedException>(() => DropAsync(runner, _newer));

        failure.Message.ShouldContain("git fsck --lost-found");
    }

    [Fact]
    public async Task AStashThatWasNotAppliedToAllFiles_IsKept()
    {
        Assert.SkipWhen(InstalledGit.Version < new GitVersion(2, 38, 0), "Older git does not say that it could not delete a file.");
        HeldFile.SkipForRoot();
        _repository.WriteFile("dir/file.txt", "file\n").WriteFile("dir/other.txt", "other\n").Commit("Second");
        _repository.Git("rm", "--quiet", "dir/file.txt");
        var stash = Stash("a.txt", "deletion");
        IDisposable? held = null;
        using var runner = Meanwhile(
            request => request.Arguments is ["ls-files", "--unmerged", ..],
            times: 1,
            () => held = HeldFile.Hold(_repository.FullPath("dir/file.txt")));

        try
        {
            await Should.ThrowAsync<FilesNotWrittenException>(() => ApplyAsync(runner, stash));
        }
        finally
        {
            held?.Dispose();
        }

        List()[0].ShouldBe($"{stash} On main: deletion");
    }

    private static bool IsLookAtList(GitRequest request) => request.Arguments is ["stash", "list", ..];

    private static ObservedGitRunner Meanwhile(Func<GitRequest, bool> after, int times, Action meanwhile) =>
        new(Runners.Create())
        {
            Meanwhile = request =>
            {
                if (after(request) && times-- > 0)
                {
                    meanwhile();
                }
            },
        };

    private async Task DropAsync(ObservedGitRunner runner, string commit)
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        await StashWriteService.DropAsync(Writers.CreateTrusting(runner: runner), context, commit, Token);
    }

    private async Task ApplyAsync(ObservedGitRunner runner, string commit)
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var result = await StashWriteService.ApplyAsync(Writers.CreateTrusting(runner: runner), context, commit, pop: true, restoreIndex: false, Token);
        result.Conflicts.ShouldBeFalse();
    }

    private string Stash(string file, string message)
    {
        _repository.WriteFile(file, message + "\n").Git("stash", "push", "--quiet", "--message", message);
        return _repository.Git("rev-parse", "stash@{0}");
    }

    /// <summary>Makes a stash without a look at the files, as if they were clean.</summary>
    private string StoreNew(string message)
    {
        var index = _repository.Git("commit-tree", "-p", "HEAD", "-m", "index", "HEAD^{tree}");
        var commit = _repository.Git("commit-tree", "-p", "HEAD", "-p", index, "-m", message, "HEAD^{tree}");
        Store(commit, message);
        return commit;
    }

    private void Store(string commit, string message) => _repository.Git("stash", "store", "--quiet", "--message", message, commit);

    private string[] List() => _repository.Git("stash", "list", "--format=%H %gs").Split('\n');
}
