using Burl.Core.Repositories;
using Burl.Core.Watching;
using Burl.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Burl.Core.Tests.Watching;

/// <summary>Real file-system events from a real repository changed with plain git.</summary>
public sealed class RepositoryWatchersTests : IAsyncLifetime
{
    private static readonly TimeSpan EventTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(1);

    private readonly TestRepository _repository = TestRepository.Create();
    private readonly RepositoryRegistry _registry = new(Infrastructure.Repositories.CreateOpener());
    private RepositoryWatchers _watchers = null!;
    private string _repoId = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _repository.WriteFile(".gitignore", "build/\n*.log\n").WriteFile("src/app.txt", "one\n");
        _repository.Commit("Initial");
        _watchers = new RepositoryWatchers(
            _registry,
            Options.Create(new WatcherOptions { Debounce = TimeSpan.FromMilliseconds(50), MaxDelay = TimeSpan.FromMilliseconds(250) }),
            TimeProvider.System,
            NullLoggerFactory.Instance);
        _repoId = (await _registry.OpenAsync(_repository.Path, Token)).Id;
    }

    public async ValueTask DisposeAsync()
    {
        await _watchers.DisposeAsync();
        await _registry.DisposeAsync();
        _repository.Dispose();
    }

    [Fact]
    public async Task ChangingATrackedFileReportsAStatusChange()
    {
        await using var subscription = _watchers.Subscribe(_repoId);

        _repository.WriteFile("src/app.txt", "two\n");

        await WaitForAsync(subscription, RepositoryChanges.Status);
    }

    [Fact]
    public async Task CreatingAnUntrackedFileReportsAStatusChange()
    {
        await using var subscription = _watchers.Subscribe(_repoId);

        _repository.WriteFile("notes/new.txt", "new\n");

        await WaitForAsync(subscription, RepositoryChanges.Status);
    }

    [Fact]
    public async Task ChangesToIgnoredFilesReportNothing()
    {
        await using var subscription = _watchers.Subscribe(_repoId);

        _repository.WriteFile("build/out.bin", "binary\n").WriteFile("debug.log", "log\n");

        await Task.Delay(QuietPeriod, Token);
        subscription.Events.TryRead(out var unexpected).ShouldBeFalse($"unexpected event {unexpected}");
    }

    [Fact]
    public async Task CommittingReportsRefsAndStatus()
    {
        await using var subscription = _watchers.Subscribe(_repoId);

        _repository.WriteFile("src/app.txt", "two\n");
        _repository.Commit("Second");

        await WaitForAsync(subscription, RepositoryChanges.Refs | RepositoryChanges.Status);
    }

    [Fact]
    public async Task SwitchingBranchesReportsAHeadChange()
    {
        await using var subscription = _watchers.Subscribe(_repoId);

        _repository.Git("switch", "--quiet", "-c", "topic");

        await WaitForAsync(subscription, RepositoryChanges.Head);
    }

    [Fact]
    public async Task ARepositoryWithReftableReportsRefAndHeadChanges()
    {
        using var repository = TestRepository.Create();
        Directory.Delete(repository.GitDirectory, recursive: true);
        Assert.SkipUnless(
            repository.TryGit("init", "--quiet", "--ref-format=reftable", "--initial-branch=main").ExitCode == 0,
            "git before 2.45 has no reftable.");
        repository.WriteFile("a.txt", "one\n").Commit("Initial");
        var repoId = (await _registry.OpenAsync(repository.Path, Token)).Id;
        await using var subscription = _watchers.Subscribe(repoId);

        repository.Git("branch", "topic");

        await WaitForAsync(subscription, RepositoryChanges.Refs | RepositoryChanges.Head);
        await _watchers.StopAsync(repoId);
        await _registry.CloseAsync(repoId);
    }

    [Fact]
    public async Task EverySubscriberReceivesTheChanges()
    {
        await using var first = _watchers.Subscribe(_repoId);
        await using var second = _watchers.Subscribe(_repoId);

        _repository.WriteFile("src/app.txt", "two\n");

        await WaitForAsync(first, RepositoryChanges.Status);
        await WaitForAsync(second, RepositoryChanges.Status);
    }

    [Fact]
    public async Task SubscribingAgainAfterTheLastSubscriberLeftWatchesAgain()
    {
        var first = _watchers.Subscribe(_repoId);
        await first.DisposeAsync();
        await first.Events.Completion.WaitAsync(EventTimeout, Token);

        await using var second = _watchers.Subscribe(_repoId);
        _repository.WriteFile("src/app.txt", "two\n");

        await WaitForAsync(second, RepositoryChanges.Status);
    }

    [Fact]
    public async Task StoppingARepositoryEndsItsSubscriptions()
    {
        await using var subscription = _watchers.Subscribe(_repoId);

        await _watchers.StopAsync(_repoId);

        await subscription.Events.Completion.WaitAsync(EventTimeout, Token);
    }

    [Fact]
    public void SubscribingToAnUnknownRepositoryThrows() =>
        Should.Throw<RepositoryNotFoundException>(() => _watchers.Subscribe("0000000000000000"));

    /// <summary>Reads events until together they contain <paramref name="expected"/>.</summary>
    private static async Task WaitForAsync(RepositorySubscription subscription, RepositoryChanges expected)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(EventTimeout);
        var seen = RepositoryChanges.None;
        try
        {
            while ((seen & expected) != expected)
            {
                var repositoryEvent = await subscription.Events.ReadAsync(timeout.Token);
                repositoryEvent.Failure.ShouldBeNull();
                seen |= repositoryEvent.Changes;
            }
        }
        catch (OperationCanceledException) when (!Token.IsCancellationRequested)
        {
            throw new ShouldAssertException($"Expected {expected} within {EventTimeout.TotalSeconds} s; saw {seen}.");
        }
    }
}
