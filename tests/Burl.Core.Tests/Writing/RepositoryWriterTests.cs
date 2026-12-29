using Burl.Core.Branches;
using Burl.Core.Git;
using Burl.Core.Repositories;
using Burl.Core.Staging;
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
    private static RepositoryWriter CreateWriter(GitOptions? options = null) => Writers.CreateTrusting(options);

    [Fact]
    public async Task RunAsync_AStartedWriteFinishesWhenItsCallerCancels()
    {
        var filter = new SlowFilter(_repository, "sleep 1");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var write = BranchService.SwitchAsync(_writer, context, "topic", leftCommit: null, caller.Token);
        await filter.StartedAsync(Token);
        await caller.CancelAsync();
        await write;

        _repository.Git("symbolic-ref", "--short", "HEAD").ShouldBe("topic");
        File.ReadAllText(filter.File).ShouldBe("content\n");
        File.Exists(filter.IndexLock).ShouldBeFalse();
    }

    [Fact]
    public async Task RunAsync_WaitsForAnotherProcessThatHoldsTheIndex()
    {
        _repository.WriteFile("new.txt", "new\n");
        var indexLock = Path.Combine(_repository.GitDirectory, "index.lock");
        await File.WriteAllTextAsync(indexLock, "", Token);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var stage = StagingService.StageAsync(CreateWriter(new GitOptions { IndexLockWait = TimeSpan.FromMinutes(1) }), context, ["new.txt"], Token);
        await Task.Delay(300, Token);
        stage.IsCompleted.ShouldBeFalse();
        File.Delete(indexLock);
        await stage;

        _repository.Git("status", "--porcelain").ShouldBe("A  new.txt");
    }

    [Fact]
    public async Task RunAsync_AWriteThatLeavesTheIndexAloneDoesNotWaitForIt()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Initial");
        await File.WriteAllTextAsync(Path.Combine(_repository.GitDirectory, "index.lock"), "", Token);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var writer = CreateWriter(new GitOptions { IndexLockWait = TimeSpan.FromMinutes(1) });

        await BranchService.CreateAsync(writer, context, "topic", "refs/heads/main", switchTo: false, leftCommit: null, Token)
            .WaitAsync(TimeSpan.FromSeconds(30), Token);

        _repository.Git("rev-parse", "--verify", "refs/heads/topic").ShouldNotBeEmpty();
    }

    [Fact]
    public async Task RunOnUserConfigAsync_WaitsForTheWritesOfAllRepositories()
    {
        var filter = new SlowFilter(_repository, "sleep 1");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var write = BranchService.SwitchAsync(_writer, context, "topic", leftCommit: null, Token);
        await filter.StartedAsync(Token);
        var isWritten = await _writer.RunOnUserConfigAsync(_ => Task.FromResult(write.IsCompleted), Token);

        isWritten.ShouldBeTrue();
        await write;
    }

    [Fact]
    public async Task RunOnUserConfigAsync_IsRefusedWhenAWriteTakesLong()
    {
        var filter = new SlowFilter(_repository, "sleep 1");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var writer = CreateWriter(new GitOptions { RunningWritesWait = TimeSpan.FromMilliseconds(50) });
        var isRun = false;

        var write = BranchService.SwitchAsync(writer, context, "topic", leftCommit: null, Token);
        await filter.StartedAsync(Token);
        (await Should.ThrowAsync<RepositoryLockedException>(() => writer.RunOnUserConfigAsync(_ => Task.FromResult(isRun = true), Token))).Message.ShouldContain("still writing");
        await write;

        isRun.ShouldBeFalse();
        await writer.RunOnUserConfigAsync(_ => Task.FromResult(isRun = true), Token);
        isRun.ShouldBeTrue();
    }

    [Fact]
    public async Task RunOnConfigAsync_IsRefusedWhenAWriteOfTheRepositoryTakesLong()
    {
        var filter = new SlowFilter(_repository, "sleep 1");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var writer = CreateWriter(new GitOptions { RunningWritesWait = TimeSpan.FromMilliseconds(200) });
        var isRun = false;

        var write = BranchService.SwitchAsync(writer, context, "topic", leftCommit: null, Token);
        await filter.StartedAsync(Token);
        (await Should.ThrowAsync<RepositoryLockedException>(() => writer.RunOnConfigAsync(context, (_, _) => Task.FromResult(isRun = true), Token))).Message.ShouldContain("still writing");
        using var caller = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));
        await Should.ThrowAsync<OperationCanceledException>(() => writer.RunOnConfigAsync(context, (_, _) => Task.FromResult(isRun = true), caller.Token));
        await write;

        isRun.ShouldBeFalse();
        await writer.RunOnConfigAsync(
            context,
            async (_, token) =>
            {
                await Task.Delay(400, token);
                return isRun = true;
            },
            Token);
        isRun.ShouldBeTrue();
    }

    [Fact]
    public async Task RunOnUserConfigAsync_LetsNoWriteAndNoSaveStartMeanwhile()
    {
        _repository.WriteFile("a.txt", "a\n").Commit("Initial");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var end = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var change = _writer.RunOnUserConfigAsync(_ => end.Task, Token);
        var second = _writer.RunOnUserConfigAsync(_ => Task.FromResult(end.Task.IsCompleted), Token);
        var cancelled = _writer.RunOnRefsAsync(context, (_, _) => Task.CompletedTask, caller.Token);
        await Task.Delay(100, Token);
        await caller.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(() => cancelled);
        var isWrittenAfterwards = false;
        var write = _writer.RunOnRefsAsync(
            context,
            (_, _) =>
            {
                isWrittenAfterwards = end.Task.IsCompleted;
                return Task.CompletedTask;
            },
            Token);
        var save = _writer.RunOnFilesAsync(context, _ => Task.FromResult(end.Task.IsCompleted), Token);
        await Task.Delay(200, Token);
        end.SetResult(true);

        await change;
        await write;
        isWrittenAfterwards.ShouldBeTrue();
        (await save).ShouldBeTrue();
        (await second).ShouldBeTrue();
    }

    [Fact]
    public async Task CompleteAsync_LetsNoChangeOfTheSettingsStart()
    {
        await _writer.CompleteAsync();

        var change = _writer.RunOnUserConfigAsync(_ => Task.FromResult(true), Token);
        await Task.Delay(100, Token);

        change.IsCompleted.ShouldBeFalse();
    }

    [Fact]
    public async Task RunAsync_AWaitingWriteIsCancelledBeforeItStarts()
    {
        var filter = new SlowFilter(_repository, "sleep 1");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var running = BranchService.SwitchAsync(_writer, context, "topic", leftCommit: null, Token);
        await filter.StartedAsync(Token);
        var waiting = BranchService.CreateAsync(_writer, context, "other", "refs/heads/main", switchTo: false, leftCommit: null, caller.Token);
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

        await BranchService.SwitchAsync(writer, context, "topic", leftCommit: null, Token);

        _repository.Git("symbolic-ref", "--short", "HEAD").ShouldBe("topic");
    }

    [Theory]
    [InlineData("hash-object", "-w", "--stdin")]
    [InlineData("stash", "create")]
    public async Task ConvertAsync_RefusesACommandThatChangesTheRepository(params string[] arguments)
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<ArgumentException>(() => _writer.RunAsync(
            context, (session, token) => session.ConvertAsync(arguments, WriteInput.None, token), Token));
        await Should.ThrowAsync<ArgumentException>(() => _writer.RunAsync(
            context, (session, token) => session.ConvertAsync(arguments, (output, _) => Task.CompletedTask, token), Token));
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

        await BranchService.CreateAsync(_writer, context, "other", "refs/heads/main", switchTo: false, leftCommit: null, Token);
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
        await BranchService.CreateAsync(_writer, context, "local", "refs/heads/main", switchTo: false, leftCommit: null, Token);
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
        var writer = Writers.Create();

        await Should.ThrowAsync<WritesNotAllowedException>(() =>
            writer.RunInBackgroundAsync(context, (_, _) => throw new InvalidOperationException("It must not start."), Token));
    }

    [Fact]
    public async Task CompleteAsync_WaitsForTheRunningWrite()
    {
        var filter = new SlowFilter(_repository, "sleep 1");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var write = BranchService.SwitchAsync(_writer, context, "topic", leftCommit: null, Token);
        await filter.StartedAsync(Token);
        var completed = _writer.CompleteAsync();
        completed.IsCompleted.ShouldBeFalse();
        await completed;

        File.Exists(filter.IndexLock).ShouldBeFalse();
        File.ReadAllText(filter.File).ShouldBe("content\n");
        await write;
    }

    [Fact]
    public async Task ResolveAsync_FindsNothingBeforeTheFirstCommit()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await ResolveAsync(context, "HEAD^{commit}")).ShouldBeNull();

        var commit = _repository.WriteFile("a.txt", "a\n").Commit("First");
        (await ResolveAsync(context, "HEAD^{commit}")).ShouldBe(commit);
        (await ResolveAsync(context, "HEAD^^{commit}")).ShouldBeNull();
        (await ResolveAsync(context, "refs/stash")).ShouldBeNull();
        (await ResolveAsync(context, new string('1', 40) + "^{commit}")).ShouldBeNull();
    }

    [Fact]
    public async Task ResolveAsync_DoesNotTakeACommitThatGitCannotReadForAMissingOne()
    {
        var commit = _repository.WriteFile("a.txt", "a\n").Commit("First");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        using (HeldFile.HideContent(Path.Combine(_repository.GitDirectory, "objects", commit[..2], commit[2..])))
        {
            (await Should.ThrowAsync<GitRefusedException>(() => ResolveAsync(context, "HEAD^{commit}"))).Output.ShouldContain(commit);
        }

        (await ResolveAsync(context, "HEAD^{commit}")).ShouldBe(commit);
    }

    [Theory]
    [InlineData("HEAD^{commit}")]
    [InlineData("HEAD^2")]
    public async Task ResolveAsync_DoesNotTakeWhatADamagedCommitNamesForMissing(string revision)
    {
        var commit = _repository.WriteFile("a.txt", "a\n").Commit("First");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        (await ResolveAsync(context, "HEAD^2")).ShouldBeNull();

        _repository.DamageObject(commit, ObjectDamage.Empty);

        await Should.ThrowAsync<GitRefusedException>(() => ResolveAsync(context, revision));
    }

    private Task<string?> ResolveAsync(RepositoryContext context, string revision) =>
        _writer.RunAsync(context, (session, token) => session.ResolveAsync(revision, token), Token);
}
