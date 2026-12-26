using Burl.Core.Branches;
using Burl.Core.Repositories;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Trust;
using Burl.Core.Writing;
using Burl.Testing;
using NSubstitute;

namespace Burl.Core.Tests.Branches;

public sealed class BranchServiceTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly string _first;
    private readonly string _second;

    public BranchServiceTests()
    {
        _repository.WriteFile("a.txt", "a\n");
        _first = _repository.Commit("First");
        _repository.WriteFile("a.txt", "b\n");
        _second = _repository.Commit("Second");
    }

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RepositoryWriter Writer => Writers.Create();

    private static RepositoryWriter TrustingWriter => Writers.CreateTrusting();

    [Fact]
    public async Task CreateAsync_CreatesABranchAtACommitAndSwitchesToIt()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await BranchService.CreateAsync(Writer, context, "topic", _first, switchTo: true, leftCommit: null, Token);

        _repository.Git("symbolic-ref", "--short", "HEAD").ShouldBe("topic");
        _repository.Git("rev-parse", "HEAD").ShouldBe(_first);
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("a\n");
        _repository.TryGit("config", "branch.topic.merge").ExitCode.ShouldBe(1);
    }

    /// <summary>Commits without a branch, on top of <c>main</c>.</summary>
    private string CommitDetached(int count)
    {
        _repository.Git("switch", "--quiet", "--detach");
        for (var i = 0; i < count; i++)
        {
            _repository.WriteFile("work.txt", $"{i}\n").Commit("Work");
        }

        return _repository.Git("rev-parse", "HEAD");
    }

    private Task LeaveAsync(string step, RepositoryContext context, string? leftCommit) => step switch
    {
        "switch" => BranchService.SwitchAsync(Writer, context, "main", leftCommit, Token),
        "check out" => BranchService.DetachAsync(Writer, context, _first, leftCommit, Token),
        "new branch" => BranchService.CreateAsync(Writer, context, "topic", "refs/heads/main", switchTo: true, leftCommit, Token),
        _ => throw new ArgumentOutOfRangeException(nameof(step), step, null),
    };

    [Theory]
    [InlineData("switch")]
    [InlineData("check out")]
    [InlineData("new branch")]
    public async Task CommitsWithoutABranchAreLeftOnlyWhenTheUserAgreed(string step)
    {
        var commit = CommitDetached(2);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var question = await Should.ThrowAsync<CommitsLeftBehindException>(() => LeaveAsync(step, context, leftCommit: null));

        question.Commit.ShouldBe(commit);
        question.Count.ShouldBe(2);
        _repository.Git("rev-parse", "HEAD").ShouldBe(commit);
        _repository.Git("branch", "--list", "topic").ShouldBeEmpty();

        var newer = _repository.WriteFile("work.txt", "more\n").Commit("More work");
        (await Should.ThrowAsync<CommitsLeftBehindException>(() => LeaveAsync(step, context, commit))).Commit.ShouldBe(newer);

        await LeaveAsync(step, context, newer);

        _repository.Git("rev-parse", "HEAD").ShouldBe(step == "check out" ? _first : _second);
    }

    [Theory]
    [InlineData("branch")]
    [InlineData("tag")]
    [InlineData("nothing new")]
    public async Task SwitchAsync_DoesNotAskWhenABranchOrTagHasTheCommits(string kept)
    {
        CommitDetached(kept == "nothing new" ? 0 : 1);
        if (kept != "nothing new")
        {
            _repository.Git(kept, "kept");
        }

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await BranchService.SwitchAsync(Writer, context, "main", leftCommit: null, Token);

        _repository.Git("symbolic-ref", "--short", "HEAD").ShouldBe("main");
    }

    [Fact]
    public async Task DetachAsync_DoesNotAskOnTheWayToALaterCommit()
    {
        var earlier = CommitDetached(1);
        var later = _repository.WriteFile("work.txt", "later\n").Commit("Later");
        _repository.Git("checkout", "--quiet", earlier);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await BranchService.DetachAsync(Writer, context, later, leftCommit: null, Token);
        await BranchService.CreateAsync(Writer, context, "topic", later, switchTo: true, leftCommit: null, Token);

        _repository.Git("rev-parse", "HEAD").ShouldBe(later);
    }

    [Fact]
    public async Task SwitchAsync_AStashDoesNotKeepTheCommitItWasMadeOn()
    {
        var commit = CommitDetached(1);
        _repository.WriteFile("work.txt", "changed\n").Git("stash");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<CommitsLeftBehindException>(() => LeaveAsync("switch", context, leftCommit: null))).Commit.ShouldBe(commit);
    }

    [Fact]
    public async Task SwitchAsync_AsksAlsoWhenGitCannotReadABranch()
    {
        _repository.Git("switch", "--quiet", "--create", "damaged");
        var damaged = _repository.WriteFile("b.txt", "b\n").Commit("Damaged");
        _repository.Git("switch", "--quiet", "main");
        var commit = CommitDetached(1);
        _repository.DamageObject(damaged, ObjectDamage.Deleted);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var question = await Should.ThrowAsync<CommitsLeftBehindException>(() => LeaveAsync("switch", context, leftCommit: null));
        question.Count.ShouldBe(1);

        await LeaveAsync("switch", context, commit);

        _repository.Git("symbolic-ref", "--short", "HEAD").ShouldBe("main");
    }

    [Fact]
    public async Task SwitchAsync_DuringARebase_IsRefusedByGitWithoutAQuestion()
    {
        _repository.Git("switch", "--quiet", "--create", "topic", _first);
        _repository.WriteFile("c.txt", "c\n").Commit("Clean");
        _repository.WriteFile("a.txt", "topic\n").Commit("Conflict");
        _repository.TryGit("rebase", "main").ExitCode.ShouldBe(1);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<GitRefusedException>(() => LeaveAsync("switch", context, leftCommit: null))).Output.ShouldContain("while rebasing");
    }

    [Fact]
    public async Task ABranchOfABareRepositoryIsCreatedRenamedAndDeleted()
    {
        var bare = Path.Combine(_repository.Path, "bare.git");
        _repository.Git("clone", "--quiet", "--bare", ".", bare);
        await using var context = await Infrastructure.Repositories.OpenAsync(bare);

        await BranchService.CreateAsync(TrustingWriter, context, "topic", _second, switchTo: false, leftCommit: null, Token);
        await BranchService.RenameAsync(TrustingWriter, context, "topic", "renamed", Token);
        GitCli.Expect(bare, null, "rev-parse", "refs/heads/renamed").ShouldBe(_second);

        await BranchService.DeleteAsync(TrustingWriter, context, "renamed", unmergedCommit: null, Token);
        GitCli.Expect(bare, null, "branch", "--format=%(refname:short)").ShouldBe("main");
    }

    [Fact]
    public async Task CreateAsync_ARefusedSwitchLeavesNoBranch()
    {
        _repository.WriteFile("a.txt", "edited\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<GitRefusedException>(() =>
            BranchService.CreateAsync(Writer, context, "topic", _first, switchTo: true, leftCommit: null, Token));

        refused.Output.ShouldContain("a.txt");
        _repository.Git("branch", "--format=%(refname:short)").ShouldBe("main");
        _repository.Git("symbolic-ref", "--short", "HEAD").ShouldBe("main");
    }

    [Fact]
    public async Task CreateAsync_ANameInTheWayOfAnotherBranchChangesNothing()
    {
        _repository.Git("branch", "feat");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<GitRefusedException>(() =>
            BranchService.CreateAsync(Writer, context, "feat/x", _first, switchTo: true, leftCommit: null, Token));

        refused.Output.ShouldContain("refs/heads/feat");
        _repository.Git("symbolic-ref", "--short", "HEAD").ShouldBe("main");
        _repository.Git("status", "--porcelain").ShouldBeEmpty();
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("b\n");
    }

    [Theory]
    [InlineData("main")]
    [InlineData("other")]
    public async Task CreateAsync_ChecksARemoteBranchOutBeforeTheFirstCommit(string name)
    {
        using var empty = TestRepository.Create();
        empty.Git("fetch", "--quiet", _repository.Path, "main:refs/remotes/origin/main");
        empty.Git("config", "remote.origin.url", "https://example.com/repo.git");
        empty.Git("config", "remote.origin.fetch", "+refs/heads/*:refs/remotes/origin/*");
        await using var context = await Infrastructure.Repositories.OpenAsync(empty.Path);

        await BranchService.CreateAsync(Writer, context, name, "refs/remotes/origin/main", switchTo: true, leftCommit: null, Token);

        empty.Git("symbolic-ref", "--short", "HEAD").ShouldBe(name);
        empty.Git("status", "--porcelain").ShouldBeEmpty();
        File.ReadAllText(empty.FullPath("a.txt")).ShouldBe("b\n");
        empty.Git("config", $"branch.{name}.merge").ShouldBe("refs/heads/main");
    }

    [Theory]
    [InlineData("switch", "older")]
    [InlineData("detach", null)]
    [InlineData("create", "topic")]
    public async Task AFailedPostCheckoutHookIsNotARefusal(string operation, string? branch)
    {
        _repository.Git("branch", "older", _first);
        _repository.WriteHook("post-checkout", "#!/bin/sh\necho 'tool not found' >&2\nexit 2\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failed = await Should.ThrowAsync<CheckoutHookFailedException>(() => operation switch
        {
            "switch" => BranchService.SwitchAsync(TrustingWriter, context, "older", leftCommit: null, Token),
            "detach" => BranchService.DetachAsync(TrustingWriter, context, _first, leftCommit: null, Token),
            _ => BranchService.CreateAsync(TrustingWriter, context, "topic", _first, switchTo: true, leftCommit: null, Token),
        });

        failed.Output.ShouldBe("tool not found");
        _repository.Git("rev-parse", "HEAD").ShouldBe(_first);
        _repository.Git("branch", "--show-current").ShouldBe(branch ?? string.Empty);
        _repository.Git("status", "--porcelain").ShouldBeEmpty();
    }

    [Fact]
    public async Task SwitchAsync_ARefusalIsNotAFailedHook()
    {
        _repository.Git("branch", "older", _first);
        _repository.WriteHook("post-checkout", "#!/bin/sh\nexit 2\n");
        _repository.WriteFile("a.txt", "edited\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<GitRefusedException>(() => BranchService.SwitchAsync(TrustingWriter, context, "older", leftCommit: null, Token));

        refused.Output.ShouldContain("a.txt");
        _repository.Git("symbolic-ref", "--short", "HEAD").ShouldBe("main");
    }

    [Theory]
    [InlineData(false, "main")]
    [InlineData(true, "feature")]
    public async Task CreateAsync_FromARemoteBranchTracksIt(bool switchTo, string current)
    {
        _repository.Git("update-ref", "refs/remotes/origin/feature", _first);
        _repository.Git("config", "remote.origin.url", "https://example.com/repo.git");
        _repository.Git("config", "remote.origin.fetch", "+refs/heads/*:refs/remotes/origin/*");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await BranchService.CreateAsync(Writer, context, "feature", "refs/remotes/origin/feature", switchTo, leftCommit: null, Token);

        _repository.Git("rev-parse", "feature").ShouldBe(_first);
        _repository.Git("config", "branch.feature.remote").ShouldBe("origin");
        _repository.Git("config", "branch.feature.merge").ShouldBe("refs/heads/feature");
        _repository.Git("symbolic-ref", "--short", "HEAD").ShouldBe(current);
    }

    [Fact]
    public async Task CreateAsync_RefusesAnExistingNameAndUnknownStartPoints()
    {
        _repository.Git("branch", "topic");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<GitRefusedException>(() =>
            BranchService.CreateAsync(Writer, context, "topic", _first, switchTo: false, leftCommit: null, Token));
        refused.Output.ShouldContain("already exists");
        await Should.ThrowAsync<ArgumentException>(() =>
            BranchService.CreateAsync(Writer, context, "other", "refs/heads/missing", switchTo: false, leftCommit: null, Token));
        await Should.ThrowAsync<ArgumentException>(() =>
            BranchService.CreateAsync(Writer, context, "other", "main", switchTo: false, leftCommit: null, Token));
        await Should.ThrowAsync<ArgumentException>(() =>
            BranchService.CreateAsync(Writer, context, "bad name", _first, switchTo: false, leftCommit: null, Token));
    }

    [Fact]
    public async Task SwitchAsync_KeepsLocalChangesAndRefusesWhenTheyWouldBeLost()
    {
        _repository.Git("branch", "older", _first);
        _repository.WriteFile("b.txt", "untracked\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await BranchService.SwitchAsync(Writer, context, "older", leftCommit: null, Token);

        _repository.Git("symbolic-ref", "--short", "HEAD").ShouldBe("older");
        File.ReadAllText(_repository.FullPath("b.txt")).ShouldBe("untracked\n");

        _repository.WriteFile("a.txt", "edited\n");
        var refused = await Should.ThrowAsync<GitRefusedException>(() => BranchService.SwitchAsync(Writer, context, "main", leftCommit: null, Token));
        refused.Output.ShouldContain("a.txt");
        _repository.Git("symbolic-ref", "--short", "HEAD").ShouldBe("older");
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("edited\n");
    }

    [Fact]
    public async Task SwitchAsync_RefusesAMissingBranch()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<ArgumentException>(() => BranchService.SwitchAsync(Writer, context, "missing", leftCommit: null, Token));
    }

    [Fact]
    public async Task DetachAsync_ChecksOutACommitWithoutABranch()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await BranchService.DetachAsync(Writer, context, _first[..8], leftCommit: null, Token);

        _repository.TryGit("symbolic-ref", "HEAD").ExitCode.ShouldNotBe(0);
        _repository.Git("rev-parse", "HEAD").ShouldBe(_first);
        await Should.ThrowAsync<ArgumentException>(() => BranchService.DetachAsync(Writer, context, "main", leftCommit: null, Token));
    }

    [Fact]
    public async Task DeleteAsync_RefusesAnUnmergedBranchUnlessTheUserAgreed()
    {
        _repository.Git("switch", "--quiet", "-c", "topic");
        _repository.WriteFile("c.txt", "c\n");
        _repository.Commit("Topic work");
        _repository.Git("switch", "--quiet", "main");
        _repository.Git("branch", "merged", _first);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await BranchService.DeleteAsync(Writer, context, "merged", unmergedCommit: null, Token);
        var notMerged = await Should.ThrowAsync<BranchNotMergedException>(() =>
            BranchService.DeleteAsync(Writer, context, "topic", unmergedCommit: null, Token));
        notMerged.Branch.ShouldBe("topic");
        notMerged.Commit.ShouldBe(_repository.Git("rev-parse", "topic"));

        await BranchService.DeleteAsync(Writer, context, "topic", notMerged.Commit, Token);

        _repository.Git("branch", "--format=%(refname:short)").ShouldBe("main");
    }

    [Fact]
    public async Task DeleteAsync_KeepsAnUnmergedBranchThatGotCommitsAfterTheQuestion()
    {
        _repository.Git("switch", "--quiet", "-c", "topic");
        _repository.WriteFile("c.txt", "c\n").Commit("Topic work");
        var agreed = _repository.Git("rev-parse", "HEAD");
        _repository.WriteFile("d.txt", "d\n").Commit("More topic work");
        var latest = _repository.Git("rev-parse", "HEAD");
        _repository.Git("switch", "--quiet", "main");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var moved = await Should.ThrowAsync<BranchMovedException>(() => BranchService.DeleteAsync(Writer, context, "topic", agreed, Token));

        moved.Branch.ShouldBe("topic");
        _repository.Git("rev-parse", "topic").ShouldBe(latest);
    }

    [Fact]
    public async Task DeleteAsync_RefusesTheCurrentBranch()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<GitRefusedException>(() => BranchService.DeleteAsync(Writer, context, "main", unmergedCommit: _repository.Git("rev-parse", "main"), Token));
    }

    [Fact]
    public async Task RenameAsync_MovesTheBranchAndRefusesAnExistingName()
    {
        _repository.Git("branch", "topic", _first);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await BranchService.RenameAsync(Writer, context, "topic", "feature/topic", Token);

        _repository.Git("rev-parse", "feature/topic").ShouldBe(_first);
        await Should.ThrowAsync<GitRefusedException>(() => BranchService.RenameAsync(Writer, context, "feature/topic", "main", Token));
        _repository.Git("rev-parse", "main").ShouldBe(_second);
    }

    [Fact]
    public async Task RenameAsync_ChangesTheLetterCaseOfAName()
    {
        _repository.Git("switch", "--quiet", "--create", "Topic", _first);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await BranchService.RenameAsync(Writer, context, "Topic", "topic", Token);

        _repository.Git("for-each-ref", "--format=%(refname:short) %(objectname)", "refs/heads").ShouldBe($"main {_second}\ntopic {_first}");
        _repository.Git("symbolic-ref", "HEAD").ShouldBe("refs/heads/topic");
    }

    [Fact]
    public async Task RenameAsync_RefusesAnExistingNameInOtherLetterCase()
    {
        Assert.SkipWhen(Path.Exists(_repository.FullPath(".GIT")), "The file system has one file for both, so there cannot be two such branches.");
        _repository.Git("branch", "Topic", _first);
        _repository.Git("branch", "topic", _second);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<GitRefusedException>(() => BranchService.RenameAsync(Writer, context, "Topic", "topic", Token));

        _repository.Git("rev-parse", "refs/heads/topic").ShouldBe(_second);
    }
}
