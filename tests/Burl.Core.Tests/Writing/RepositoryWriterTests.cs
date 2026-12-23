using Burl.Core.Branches;
using Burl.Core.Git;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Trust;
using Burl.Core.Writing;
using Burl.Testing;
using NSubstitute;

namespace Burl.Core.Tests.Writing;

public sealed class RepositoryWriterTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly RepositoryWriter _writer = CreateWriter();

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The repository defines a filter, so it is trusted.</summary>
    private static RepositoryWriter CreateWriter(GitOptions? options = null)
    {
        var store = Substitute.For<IRepositoryTrustStore>();
        store.IsTrustedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(true);
        return new RepositoryWriter(new RepositoryTrust(Runners.Create(options), store));
    }

    [Fact]
    public async Task RunAsync_AStartedWriteFinishesWhenItsCallerCancels()
    {
        var filter = new SlowFilter(_repository, "sleep 1");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var write = BranchService.SwitchAsync(_writer, context, "topic", caller.Token);
        await filter.StartedAsync(Token);
        await caller.CancelAsync();
        await write;

        _repository.Git("symbolic-ref", "--short", "HEAD").ShouldBe("topic");
        File.ReadAllText(filter.File).ShouldBe("content\n");
        File.Exists(filter.IndexLock).ShouldBeFalse();
    }

    [Fact]
    public async Task RunAsync_AWaitingWriteIsCancelledBeforeItStarts()
    {
        var filter = new SlowFilter(_repository, "sleep 1");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var running = BranchService.SwitchAsync(_writer, context, "topic", Token);
        await filter.StartedAsync(Token);
        var waiting = BranchService.CreateAsync(_writer, context, "other", "refs/heads/main", switchTo: false, caller.Token);
        await caller.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => waiting);
        await running;
        _repository.TryGit("rev-parse", "--verify", "--quiet", "refs/heads/other").ExitCode.ShouldNotBe(0);
    }

    [Fact]
    public async Task RunAsync_AWriteMayTakeLongerThanARead()
    {
        var writer = CreateWriter(new GitOptions { DefaultTimeout = TimeSpan.FromSeconds(1), HookTimeout = TimeSpan.FromMinutes(1) });
        _ = new SlowFilter(_repository, "sleep 2");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await BranchService.SwitchAsync(writer, context, "topic", Token);

        _repository.Git("symbolic-ref", "--short", "HEAD").ShouldBe("topic");
    }

    [Fact]
    public async Task RunNetworkAsync_StaysCancellableAndReleasesTheRepository()
    {
        var filter = new SlowFilter(_repository, "sleep 30");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var write = _writer.RunNetworkAsync(
            context,
            (session, token) => session.RunAsync(["switch", "--quiet", "--no-guess", "topic"], token),
            caller.Token);
        await filter.StartedAsync(Token);
        await caller.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(() => write);

        await BranchService.CreateAsync(_writer, context, "other", "refs/heads/main", switchTo: false, Token);
        _repository.Git("rev-parse", "other").ShouldBe(_repository.Git("rev-parse", "main"));
    }

    [Fact]
    public async Task RunInBackgroundAsync_LetsLocalWritesRunAndGivesWayToANetworkWrite()
    {
        var filter = new SlowFilter(_repository, "sleep 30");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var background = _writer.RunInBackgroundAsync(
            context,
            (session, token) => session.RunAsync(["switch", "--quiet", "--no-guess", "topic"], token),
            Token);
        await filter.StartedAsync(Token);
        (await _writer.RunInBackgroundAsync(context, (_, _) => Task.CompletedTask, Token)).ShouldBeFalse();
        await BranchService.CreateAsync(_writer, context, "local", "refs/heads/main", switchTo: false, Token);
        background.IsCompleted.ShouldBeFalse();

        var backgroundDuringNetwork = await _writer.RunNetworkAsync(
            context,
            (_, token) => _writer.RunInBackgroundAsync(context, (_, _) => Task.CompletedTask, token),
            Token);

        (await background).ShouldBeFalse();
        backgroundDuringNetwork.ShouldBeFalse();
        (await _writer.RunInBackgroundAsync(context, (_, _) => Task.CompletedTask, Token)).ShouldBeTrue();
    }

    [Fact]
    public async Task RunInBackgroundAsync_IsRefusedInAnUntrustedRepository()
    {
        _ = new SlowFilter(_repository, "true");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var writer = new RepositoryWriter(new RepositoryTrust(Runners.Create(), Substitute.For<IRepositoryTrustStore>()));

        await Should.ThrowAsync<WritesNotAllowedException>(() =>
            writer.RunInBackgroundAsync(context, (_, _) => throw new InvalidOperationException("It must not start."), Token));
    }

    [Fact]
    public async Task CompleteAsync_WaitsForTheRunningWrite()
    {
        var filter = new SlowFilter(_repository, "sleep 1");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var write = BranchService.SwitchAsync(_writer, context, "topic", Token);
        await filter.StartedAsync(Token);
        var completed = _writer.CompleteAsync();
        completed.IsCompleted.ShouldBeFalse();
        await completed;

        File.Exists(filter.IndexLock).ShouldBeFalse();
        File.ReadAllText(filter.File).ShouldBe("content\n");
        await write;
    }
}
