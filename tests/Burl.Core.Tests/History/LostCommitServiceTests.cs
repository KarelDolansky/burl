using Burl.Core.History;
using Burl.Testing;

namespace Burl.Core.Tests.History;

public sealed class LostCommitServiceTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();

    public void Dispose() => _repository.Dispose();

    [Fact]
    public async Task ANewRepositoryHasNoLostCommits()
    {
        (await ListAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task FindsTheCommitsAResetTookOffTheBranch()
    {
        Commit("One");
        Commit("Two");
        var tip = Commit("Three");
        _repository.Git("reset", "--quiet", "--hard", "HEAD~2");

        var lost = (await ListAsync()).ShouldHaveSingleItem();

        lost.Commit.Id.ShouldBe(tip);
        lost.Commit.Subject.ShouldBe("Three");
        lost.Commits.ShouldBe(2);
        lost.LostBy.ShouldBe("reset: moving to HEAD~2");
        lost.LostAt.ShouldNotBeNull().ShouldBe(DateTimeOffset.Now, TimeSpan.FromMinutes(5));
    }

    [Fact]
    public async Task FindsAnAmendedCommitAndADeletedBranch()
    {
        Commit("One");
        var amended = Commit("Tpyo");
        _repository.Git("commit", "--quiet", "--amend", "--message", "Typo");
        _repository.Git("switch", "--quiet", "--create", "topic");
        var onTopic = Commit("Topic");
        _repository.Git("switch", "--quiet", "main");
        _repository.Git("branch", "--quiet", "-D", "topic");

        var lost = await ListAsync();

        lost.Select(entry => entry.Commit.Id).ShouldBe([onTopic, amended], ignoreOrder: true);
        lost.Single(entry => entry.Commit.Id == amended).LostBy.ShouldBe("commit (amend): Typo");
        lost.Single(entry => entry.Commit.Id == onTopic).LostBy.ShouldBe("checkout: moving from topic to main");
    }

    [Fact]
    public async Task ACommitThatHeadNeverLeftHasNoReason()
    {
        Commit("One");
        var other = Commit("Two");
        _repository.Git("branch", "other");
        _repository.Git("reset", "--quiet", "--hard", "HEAD~1");
        var tree = _repository.Git("rev-parse", "HEAD^{tree}").Trim();
        var written = _repository.Git("commit-tree", "-m", "Written", "-p", other, tree).Trim();
        _repository.Git("branch", "--force", "other", written);
        _repository.Git("branch", "--force", "other", other);

        var lost = (await ListAsync()).ShouldHaveSingleItem();

        lost.Commit.Id.ShouldBe(written);
        lost.LostBy.ShouldBeNull();
        lost.LostAt.ShouldBeNull();
    }

    [Fact]
    public async Task ABranchAtTheCommitTakesItOffTheList()
    {
        Commit("One");
        var tip = Commit("Two");
        _repository.Git("reset", "--quiet", "--hard", "HEAD~1");
        _repository.Git("branch", "rescued", tip);

        (await ListAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task StashesAndOtherWorktreesAreNotLost()
    {
        Commit("One");
        foreach (var content in new[] { "first\n", "second\n", "third\n" })
        {
            _repository.WriteFile("file.txt", content);
            _repository.Git("stash", "push", "--quiet");
        }

        var worktree = _repository.Path + "-worktree";
        try
        {
            _repository.Git("worktree", "add", "--quiet", "--detach", worktree);
            GitCli.Expect(worktree, null, "commit", "--quiet", "--allow-empty", "--message", "Detached");

            (await ListAsync()).ShouldBeEmpty();
        }
        finally
        {
            TestDirectory.Delete(worktree);
        }
    }

    private string Commit(string message)
    {
        _repository.WriteFile("file.txt", message + "\n");
        return _repository.Commit(message);
    }

    private async Task<IReadOnlyList<LostCommit>> ListAsync()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        return await LostCommitService.ListAsync(context, TestContext.Current.CancellationToken);
    }
}
