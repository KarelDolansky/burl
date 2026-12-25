using Burl.Core.Branches;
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

        await BranchService.CreateAsync(Writer, context, "topic", _first, switchTo: true, Token);

        _repository.Git("symbolic-ref", "--short", "HEAD").ShouldBe("topic");
        _repository.Git("rev-parse", "HEAD").ShouldBe(_first);
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("a\n");
        _repository.TryGit("config", "branch.topic.merge").ExitCode.ShouldBe(1);
    }

    [Fact]
    public async Task ABranchOfABareRepositoryIsCreatedRenamedAndDeleted()
    {
        var bare = Path.Combine(_repository.Path, "bare.git");
        _repository.Git("clone", "--quiet", "--bare", ".", bare);
        await using var context = await Infrastructure.Repositories.OpenAsync(bare);

        await BranchService.CreateAsync(TrustingWriter, context, "topic", _second, switchTo: false, Token);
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
            BranchService.CreateAsync(Writer, context, "topic", _first, switchTo: true, Token));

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
            BranchService.CreateAsync(Writer, context, "feat/x", _first, switchTo: true, Token));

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

        await BranchService.CreateAsync(Writer, context, name, "refs/remotes/origin/main", switchTo: true, Token);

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
            "switch" => BranchService.SwitchAsync(TrustingWriter, context, "older", Token),
            "detach" => BranchService.DetachAsync(TrustingWriter, context, _first, Token),
            _ => BranchService.CreateAsync(TrustingWriter, context, "topic", _first, switchTo: true, Token),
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

        var refused = await Should.ThrowAsync<GitRefusedException>(() => BranchService.SwitchAsync(TrustingWriter, context, "older", Token));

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

        await BranchService.CreateAsync(Writer, context, "feature", "refs/remotes/origin/feature", switchTo, Token);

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
            BranchService.CreateAsync(Writer, context, "topic", _first, switchTo: false, Token));
        refused.Output.ShouldContain("already exists");
        await Should.ThrowAsync<ArgumentException>(() =>
            BranchService.CreateAsync(Writer, context, "other", "refs/heads/missing", switchTo: false, Token));
        await Should.ThrowAsync<ArgumentException>(() =>
            BranchService.CreateAsync(Writer, context, "other", "main", switchTo: false, Token));
        await Should.ThrowAsync<ArgumentException>(() =>
            BranchService.CreateAsync(Writer, context, "bad name", _first, switchTo: false, Token));
    }

    [Fact]
    public async Task SwitchAsync_KeepsLocalChangesAndRefusesWhenTheyWouldBeLost()
    {
        _repository.Git("branch", "older", _first);
        _repository.WriteFile("b.txt", "untracked\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await BranchService.SwitchAsync(Writer, context, "older", Token);

        _repository.Git("symbolic-ref", "--short", "HEAD").ShouldBe("older");
        File.ReadAllText(_repository.FullPath("b.txt")).ShouldBe("untracked\n");

        _repository.WriteFile("a.txt", "edited\n");
        var refused = await Should.ThrowAsync<GitRefusedException>(() => BranchService.SwitchAsync(Writer, context, "main", Token));
        refused.Output.ShouldContain("a.txt");
        _repository.Git("symbolic-ref", "--short", "HEAD").ShouldBe("older");
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("edited\n");
    }

    [Fact]
    public async Task SwitchAsync_RefusesAMissingBranch()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<ArgumentException>(() => BranchService.SwitchAsync(Writer, context, "missing", Token));
    }

    [Fact]
    public async Task DetachAsync_ChecksOutACommitWithoutABranch()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await BranchService.DetachAsync(Writer, context, _first[..8], Token);

        _repository.TryGit("symbolic-ref", "HEAD").ExitCode.ShouldNotBe(0);
        _repository.Git("rev-parse", "HEAD").ShouldBe(_first);
        await Should.ThrowAsync<ArgumentException>(() => BranchService.DetachAsync(Writer, context, "main", Token));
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
        Assert.SkipWhen(OperatingSystem.IsWindows(), "File names ignore case there, so there cannot be two such branches.");
        _repository.Git("branch", "Topic", _first);
        _repository.Git("branch", "topic", _second);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<GitRefusedException>(() => BranchService.RenameAsync(Writer, context, "Topic", "topic", Token));

        _repository.Git("rev-parse", "refs/heads/topic").ShouldBe(_second);
    }
}
