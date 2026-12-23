using Burl.Core.Committing;
using Burl.Core.Operations;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Trust;
using Burl.Core.Writing;
using Burl.Testing;
using NSubstitute;

namespace Burl.Core.Tests.Committing;

public sealed class UndoCommitServiceTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly string _initial;

    public UndoCommitServiceTests()
    {
        _repository.WriteFile("a.txt", "a\n");
        _initial = _repository.Commit("Initial");
    }

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RepositoryWriter Writer => new(new RepositoryTrust(Runners.Create(), Substitute.For<IRepositoryTrustStore>()));

    [Fact]
    public async Task UndoAsync_KeepsTheChangesStagedAndReturnsTheMessage()
    {
        _repository.WriteFile("b.txt", "b\n");
        var commit = _repository.Commit("Add b – naïve\n\nWith a body.");
        _repository.WriteFile("a.txt", "not staged\n");
        var branch = _repository.Git("symbolic-ref", "HEAD");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var undone = await UndoCommitService.UndoAsync(Writer, context, commit, evenIfPublished: false, Token);

        undone.ShouldBe(new UndoneCommit(commit, "Add b – naïve\n\nWith a body."));
        _repository.Git("rev-parse", "HEAD").ShouldBe(_initial);
        _repository.Git("symbolic-ref", "HEAD").ShouldBe(branch);
        _repository.Git("diff", "--cached", "--name-only").ShouldBe("b.txt");
        _repository.Git("diff", "--name-only").ShouldBe("a.txt");
    }

    [Fact]
    public async Task UndoAsync_RefusesWhenHeadIsAnotherCommit()
    {
        _repository.WriteFile("b.txt", "b\n");
        var commit = _repository.Commit("Add b");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<HeadMovedException>(() =>
            UndoCommitService.UndoAsync(Writer, context, _initial, evenIfPublished: false, Token));

        _repository.Git("rev-parse", "HEAD").ShouldBe(commit);
    }

    [Fact]
    public async Task UndoAsync_RefusesTheFirstCommitAndAMerge()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        (await Should.ThrowAsync<CommitNotUndoableException>(() =>
            UndoCommitService.UndoAsync(Writer, context, _initial, evenIfPublished: false, Token))).Message.ShouldContain("first commit");

        var main = _repository.Git("symbolic-ref", "--short", "HEAD");
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.WriteFile("b.txt", "b\n");
        _repository.Commit("Add b");
        _repository.Git("switch", "--quiet", main);
        _repository.Git("-c", "user.name=Alice Example", "-c", "user.email=alice@example.com", "merge", "--quiet", "--no-ff", "--no-edit", "topic");
        var merge = _repository.Git("rev-parse", "HEAD");

        (await Should.ThrowAsync<CommitNotUndoableException>(() =>
            UndoCommitService.UndoAsync(Writer, context, merge, evenIfPublished: false, Token))).Message.ShouldContain("merge commit");
        _repository.Git("rev-parse", "HEAD").ShouldBe(merge);
    }

    [Fact]
    public async Task UndoAsync_AsksBeforeUndoingACommitOnARemoteBranch()
    {
        _repository.WriteFile("b.txt", "b\n");
        var commit = _repository.Commit("Add b");
        _repository.Git("update-ref", "refs/remotes/origin/main", commit);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<CommitPublishedException>(() =>
            UndoCommitService.UndoAsync(Writer, context, commit, evenIfPublished: false, Token))).RemoteBranch.ShouldBe("origin/main");
        _repository.Git("rev-parse", "HEAD").ShouldBe(commit);

        await UndoCommitService.UndoAsync(Writer, context, commit, evenIfPublished: true, Token);
        _repository.Git("rev-parse", "HEAD").ShouldBe(_initial);
    }

    [Fact]
    public async Task UndoAsync_RefusesDuringAMerge()
    {
        _repository.WriteFile("b.txt", "b\n");
        var commit = _repository.Commit("Add b");
        File.WriteAllText(Path.Combine(_repository.GitDirectory, "MERGE_HEAD"), _initial + "\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<OperationInProgressException>(() =>
            UndoCommitService.UndoAsync(Writer, context, commit, evenIfPublished: false, Token));

        _repository.Git("rev-parse", "HEAD").ShouldBe(commit);
    }
}
