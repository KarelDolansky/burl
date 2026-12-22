using Burl.Core.Operations;
using Burl.Core.Repositories;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Trust;
using Burl.Core.Writing;
using Burl.Testing;
using NSubstitute;

namespace Burl.Core.Tests.Operations;

public sealed class OperationServiceTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly string _base;

    public OperationServiceTests()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.WriteFile("b.txt", "b\n");
        _base = _repository.Commit("Base");
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
    }

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RepositoryWriter Writer => new(new RepositoryTrust(Runners.Create(), Substitute.For<IRepositoryTrustStore>()));

    /// <summary>main changes <paramref name="mainFile"/>, topic changes <paramref name="topicFile"/>; HEAD stays on main.</summary>
    private void Diverge(string mainFile, string mainContent, string topicFile, string topicContent)
    {
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.WriteFile(topicFile, topicContent);
        _repository.Commit("Topic");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile(mainFile, mainContent);
        _repository.Commit("Main");
    }

    [Fact]
    public async Task MergeAsync_MergesWithGitsMessage()
    {
        Diverge("a.txt", "main\n", "b.txt", "topic\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var outcome = await OperationService.MergeAsync(Writer, context, "refs/heads/topic", Timeout, Token);

        outcome.StoppedIn.ShouldBeNull();
        _repository.Git("log", "-1", "--format=%s").ShouldBe("Merge branch 'topic'");
        _repository.Git("rev-list", "--count", "--merges", "HEAD").ShouldBe("1");
    }

    [Fact]
    public async Task MergeAsync_StopsWithConflictsAndDetailsDescribeIt_ThenAbortRestoresTheBranch()
    {
        Diverge("a.txt", "main\n", "a.txt", "topic\n");
        var head = _repository.Git("rev-parse", "HEAD");
        var topic = _repository.Git("rev-parse", "topic");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var outcome = await OperationService.MergeAsync(Writer, context, "refs/heads/topic", Timeout, Token);

        outcome.StoppedIn.ShouldBe(OperationInProgress.Merge);
        var details = await OperationDetails.ReadAsync(context, Token);
        details.Operation.ShouldBe(OperationInProgress.Merge);
        details.MergeHead.ShouldBe(topic);
        details.Message.ShouldNotBeNull().ShouldStartWith("Merge branch 'topic'");
        (await OperationService.PathsWithConflictMarkersAsync(context, ["a.txt", "b.txt"], Token)).ShouldBe(["a.txt"]);

        await Should.ThrowAsync<OperationInProgressException>(() =>
            OperationService.RebaseAsync(Writer, context, "refs/heads/topic", Timeout, Token));

        await OperationService.AbortAsync(Writer, context, Token);

        _repository.Git("rev-parse", "HEAD").ShouldBe(head);
        _repository.Git("status", "--porcelain").ShouldBeEmpty();
        (await OperationDetails.ReadAsync(context, Token)).Operation.ShouldBeNull();
    }

    [Fact]
    public async Task TakeSideAsync_KeepsOneVersionOfAConflictedFile()
    {
        Diverge("a.txt", "main\n", "a.txt", "topic\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        await OperationService.MergeAsync(Writer, context, "refs/heads/topic", Timeout, Token);

        await OperationService.TakeSideAsync(Writer, context, ["a.txt"], ConflictSide.Incoming, Token);

        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("topic\n");
        (await OperationService.PathsWithConflictMarkersAsync(context, ["a.txt"], Token)).ShouldBeEmpty();

        await OperationService.TakeSideAsync(Writer, context, ["a.txt"], ConflictSide.Head, Token);

        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("main\n");
        await Should.ThrowAsync<ArgumentException>(() =>
            OperationService.TakeSideAsync(Writer, context, ["b.txt"], ConflictSide.Head, Token));
    }

    [Fact]
    public async Task RebaseAsync_StopsAtAConflict_ContinuesWithTheMessageAndFinishes()
    {
        Diverge("a.txt", "main\n", "a.txt", "topic\n");
        _repository.Git("switch", "--quiet", "topic");
        _repository.WriteFile("c.txt", "c\n");
        _repository.Commit("Topic second");
        var main = _repository.Git("rev-parse", "main");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var outcome = await OperationService.RebaseAsync(Writer, context, "refs/heads/main", Timeout, Token);

        outcome.StoppedIn.ShouldBe(OperationInProgress.Rebase);
        var details = await OperationDetails.ReadAsync(context, Token);
        details.Branch.ShouldBe("topic");
        details.Onto.ShouldBe(main);
        details.Step.ShouldBe(1);
        details.Total.ShouldBe(2);
        details.StoppedAt.ShouldBe(_repository.Git("rev-parse", "topic~1"));

        var unresolved = await Should.ThrowAsync<ConflictsUnresolvedException>(() => OperationService.ContinueRebaseAsync(Writer, context, Timeout, Token));
        unresolved.Paths.ShouldBe(["a.txt"]);

        _repository.WriteFile("a.txt", "resolved\n");
        _repository.Git("add", "a.txt");
        var finished = await OperationService.ContinueRebaseAsync(Writer, context, Timeout, Token);

        finished.StoppedIn.ShouldBeNull();
        _repository.Git("log", "--format=%s", "main..topic").ShouldBe("Topic second\nTopic");
        _repository.Git("rev-parse", "topic~2").ShouldBe(main);
    }

    [Fact]
    public async Task SkipRebaseCommitAsync_LeavesOutTheStoppedCommit()
    {
        Diverge("a.txt", "main\n", "a.txt", "topic\n");
        _repository.Git("switch", "--quiet", "topic");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        await OperationService.RebaseAsync(Writer, context, "refs/heads/main", Timeout, Token);

        var outcome = await OperationService.SkipRebaseCommitAsync(Writer, context, Timeout, Token);

        outcome.StoppedIn.ShouldBeNull();
        _repository.Git("rev-parse", "topic").ShouldBe(_repository.Git("rev-parse", "main"));
    }

    [Fact]
    public async Task StartingRefusesUnknownRevisionsAndAbortNeedsAnOperation()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<ArgumentException>(() => OperationService.MergeAsync(Writer, context, "refs/heads/missing", Timeout, Token));
        await Should.ThrowAsync<ArgumentException>(() => OperationService.MergeAsync(Writer, context, "--abort", Timeout, Token));
        await Should.ThrowAsync<NoOperationInProgressException>(() => OperationService.AbortAsync(Writer, context, Token));
        _repository.Git("rev-parse", "HEAD").ShouldBe(_base);
    }
}
