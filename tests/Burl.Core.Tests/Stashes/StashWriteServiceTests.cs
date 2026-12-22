using Burl.Core.Stashes;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Trust;
using Burl.Core.Writing;
using Burl.Testing;
using NSubstitute;

namespace Burl.Core.Tests.Stashes;

public sealed class StashWriteServiceTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();

    public StashWriteServiceTests()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.WriteFile("b.txt", "b\n");
        _repository.Commit("First");
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
    }

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RepositoryWriter Writer => new(new RepositoryTrust(Runners.Create(), Substitute.For<IRepositoryTrustStore>()));

    private string StashId(int index) => _repository.Git("rev-parse", $"stash@{{{index}}}");

    [Fact]
    public async Task PushAsync_SavesStagedAndUnstagedChangesWithTheMessageAsWritten()
    {
        _repository.WriteFile("a.txt", "staged\n");
        _repository.Git("add", "a.txt");
        _repository.WriteFile("b.txt", "unstaged\n");
        _repository.WriteFile("new.txt", "untracked\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var created = await StashWriteService.PushAsync(Writer, context, "-wip: half done", includeUntracked: false, Token);

        created.ShouldBeTrue();
        _repository.Git("stash", "list", "--format=%gs").ShouldBe("On main: -wip: half done");
        _repository.Git("status", "--porcelain").ShouldBe("?? new.txt");
    }

    [Fact]
    public async Task PushAsync_IncludesUntrackedFilesWhenAskedAndReportsNothingToStash()
    {
        _repository.WriteFile("new.txt", "untracked\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await StashWriteService.PushAsync(Writer, context, message: " ", includeUntracked: true, Token)).ShouldBeTrue();

        _repository.Git("status", "--porcelain").ShouldBeEmpty();
        _repository.Git("stash", "list", "--format=%gs").ShouldStartWith("WIP on main:");
        (await StashWriteService.PushAsync(Writer, context, message: null, includeUntracked: true, Token)).ShouldBeFalse();
        _repository.Git("stash", "list", "--format=%gs").Split('\n').Length.ShouldBe(1);
    }

    [Fact]
    public async Task ApplyAsync_RestoresTheIndexWhenAskedAndPopDropsTheStash()
    {
        _repository.WriteFile("a.txt", "staged\n");
        _repository.Git("add", "a.txt");
        _repository.WriteFile("b.txt", "unstaged\n");
        _repository.Git("stash", "push", "--quiet");
        _repository.WriteFile("b.txt", "second\n");
        _repository.Git("stash", "push", "--quiet", "--message", "Second");
        var first = StashId(1);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var applied = await StashWriteService.ApplyAsync(Writer, context, first, pop: false, restoreIndex: true, Token);

        applied.Conflicts.ShouldBeFalse();
        _repository.Git("status", "--porcelain").ShouldBe("M  a.txt\n M b.txt");
        _repository.Git("stash", "list", "--format=%H").Split('\n').ShouldContain(first);

        _repository.Git("reset", "--quiet", "--hard");
        await StashWriteService.ApplyAsync(Writer, context, first, pop: true, restoreIndex: false, Token);

        _repository.Git("status", "--porcelain").ShouldBe(" M a.txt\n M b.txt");
        _repository.Git("stash", "list", "--format=%gs").ShouldBe("On main: Second");
    }

    [Fact]
    public async Task ApplyAsync_LeavesConflictsToResolveAndKeepsAPoppedStash()
    {
        _repository.WriteFile("a.txt", "stashed\n");
        _repository.Git("stash", "push", "--quiet");
        _repository.WriteFile("a.txt", "committed\n");
        _repository.Commit("Changed a");
        var stash = StashId(0);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var result = await StashWriteService.ApplyAsync(Writer, context, stash, pop: true, restoreIndex: false, Token);

        result.Conflicts.ShouldBeTrue();
        _repository.Git("ls-files", "--unmerged").ShouldNotBeEmpty();
        StashId(0).ShouldBe(stash);
    }

    [Fact]
    public async Task ApplyAsync_ReportsAnIndexThatCannotBeRestoredAndChangesThatWouldBeOverwritten()
    {
        _repository.WriteFile("a.txt", "staged\n");
        _repository.Git("add", "a.txt");
        _repository.Git("stash", "push", "--quiet");
        _repository.WriteFile("a.txt", "committed\n");
        _repository.Commit("Changed a");
        var stash = StashId(0);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var index = await Should.ThrowAsync<StashIndexConflictException>(() =>
            StashWriteService.ApplyAsync(Writer, context, stash, pop: false, restoreIndex: true, Token));
        index.Output.ShouldContain("--index");

        _repository.WriteFile("a.txt", "local\n");
        var refused = await Should.ThrowAsync<GitRefusedException>(() =>
            StashWriteService.ApplyAsync(Writer, context, stash, pop: false, restoreIndex: false, Token));
        refused.Output.ShouldContain("a.txt");
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("local\n");
    }

    [Fact]
    public async Task DropAsync_DeletesTheStashWithThatCommit()
    {
        _repository.WriteFile("a.txt", "one\n");
        _repository.Git("stash", "push", "--quiet", "--message", "One");
        _repository.WriteFile("a.txt", "two\n");
        _repository.Git("stash", "push", "--quiet", "--message", "Two");
        var one = StashId(1);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StashWriteService.DropAsync(Writer, context, one, Token);

        _repository.Git("stash", "list", "--format=%gs").ShouldBe("On main: Two");
        await Should.ThrowAsync<StashNotFoundException>(() => StashWriteService.DropAsync(Writer, context, one, Token));
    }
}
