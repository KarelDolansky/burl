using System.Globalization;
using Burl.Core.Repositories;
using Burl.Core.Watching;
using Burl.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Burl.Core.Tests.Watching;

/// <summary>Real file-system events from a real repository changed with plain git.</summary>
public sealed class RepositoryWatchersTests : IAsyncLifetime
{
    private static readonly TimeSpan EventTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(1);

    private readonly TestRepository _repository = TestRepository.Create();
    private readonly RepositoryRegistry _registry = new(Infrastructure.Repositories.CreateOpener());
    private readonly LimitedWatching _directories = new();
    private RepositoryWatchers _watchers = null!;
    private string _repoId = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _repository.WriteFile(".gitignore", "build/\n*.log\n").WriteFile("src/app.txt", "one\n");
        _repository.Commit("Initial");
        _watchers = new RepositoryWatchers(
            _registry,
            _directories,
            Options.Create(new WatcherOptions { Debounce = TimeSpan.FromMilliseconds(50), MaxDelay = TimeSpan.FromMilliseconds(250), PollInterval = TimeSpan.FromMilliseconds(100), WarmUp = TimeSpan.FromMilliseconds(500) }),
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
    public async Task AnEventSaysWhenTheLastChangeHappened()
    {
        await using var subscription = _watchers.Subscribe(_repoId);
        var watching = await subscription.Watching;

        _repository.Git("tag", "v1");
        var changed = await subscription.Events.ReadAsync(Token);

        changed.ChangedAt.ShouldBeGreaterThan(watching);
        changed.ChangedAt.ShouldBeLessThan(TimeProvider.System.GetTimestamp());
    }

    [Fact]
    public async Task ALaterSubscriberKnowsWhatItMissed()
    {
        await using var first = _watchers.Subscribe(_repoId);
        _repository.Git("tag", "v1");
        var changed = await first.Events.ReadAsync(Token);

        await using var second = _watchers.Subscribe(_repoId);

        (await second.Watching).ShouldBe(changed.ChangedAt);
    }

    [Fact]
    public async Task AWarmedUpRepositoryIsWatchedForAWhileWithoutASubscriber()
    {
        (await IsWatchedAsync()).ShouldBeFalse();

        _watchers.WarmUp(_repoId);

        await WaitUntilAsync(IsWatchedAsync);
        await WaitUntilAsync(async () => !await IsWatchedAsync());
    }

    [Fact]
    public async Task WarmingUpAnUnknownRepositoryDoesNothing()
    {
        _watchers.WarmUp("0000000000000000");

        await _watchers.DisposeAsync();
    }

    [Fact]
    public async Task EveryChangeOnALocalDiskIsReported()
    {
        await using var subscription = _watchers.Subscribe(_repoId);

        await subscription.Watching;

        subscription.ReportsEveryChange.ShouldBeTrue();
    }

    [Fact]
    public async Task ARepositoryCreatedAgainIsWatched()
    {
        await using var subscription = _watchers.Subscribe(_repoId);

        _repository.Recreate();
        await WaitForAsync(subscription, RepositoryChanges.Reopened | RepositoryChanges.All);
        _repository.WriteFile("src/new.txt", "new\n");

        await WaitForAsync(subscription, RepositoryChanges.Status);
    }

    [Fact]
    public async Task ARepositoryMovedAwayAndReplacedIsWatched()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows does not move a directory that is being watched.");
        await using var subscription = _watchers.Subscribe(_repoId);
        using var other = TestRepository.Create();
        other.Git("config", "user.name", "Another Example");
        var moved = _repository.Path + "-moved";

        Directory.Move(_repository.Path, moved);
        try
        {
            await WaitForAsync(subscription, RepositoryChanges.All);
            TestDirectory.Copy(other.Path, _repository.Path);
            await WaitForAsync(subscription, RepositoryChanges.Reopened);
            _repository.WriteFile("src/new.txt", "new\n");

            await WaitForAsync(subscription, RepositoryChanges.Status);
        }
        finally
        {
            TestDirectory.Delete(moved);
        }
    }

    [Fact]
    public async Task AChangedConfigReportsThatTheRepositoryWasOpenedAgain()
    {
        await using var subscription = _watchers.Subscribe(_repoId);

        _repository.Git("config", "core.fsmonitor", "hook-command");

        await WaitForAsync(subscription, RepositoryChanges.Reopened);
        _registry.Get(_repoId).Trust.IsRestricted.ShouldBeTrue();
    }

    [Fact]
    public async Task ARepositoryIsWatchedAgainOnceAnInstanceIsFree()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Only Linux limits the number of watchers.");
        _directories.Error = LimitedWatching.InstanceLimit;
        await using var subscription = _watchers.Subscribe(_repoId);
        (await NextAsync(subscription)).Failure.ShouldNotBeNull().Kind.ShouldBe(WatchFailureKind.InstanceLimit);
        subscription.ReportsEveryChange.ShouldBeFalse();

        _directories.Error = null;

        await WaitForAsync(subscription, RepositoryChanges.Reopened | RepositoryChanges.All);
        subscription.ReportsEveryChange.ShouldBeTrue();
        _repository.WriteFile("src/app.txt", "two\n");
        await WaitForAsync(subscription, RepositoryChanges.Status);
    }

    [Fact]
    public async Task ARepositoryIsWatchedAgainOnceTheWatchLimitWasRaised()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Only Linux limits the number of watched directories.");
        _directories.Error = LimitedWatching.WatchLimit;
        await using var subscription = _watchers.Subscribe(_repoId);
        (await NextAsync(subscription)).Failure.ShouldNotBeNull().CurrentLimit.ShouldBe(LimitedWatching.Limit);

        _directories.Error = null;
        await Task.Delay(QuietPeriod, Token);
        subscription.Events.TryRead(out _).ShouldBeFalse();
        _directories.Setting = 2 * LimitedWatching.Limit;

        await WaitForAsync(subscription, RepositoryChanges.Reopened | RepositoryChanges.All);
        _repository.WriteFile("src/app.txt", "two\n");
        await WaitForAsync(subscription, RepositoryChanges.Status);
    }

    [Fact]
    public async Task ARepositoryOpenedAgainStillReportsThatItIsNotWatched()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Only Linux limits the number of watched directories.");
        _directories.Error = LimitedWatching.WatchLimit;
        await using var subscription = _watchers.Subscribe(_repoId);
        await NextAsync(subscription);

        _repository.Git("config", "core.fsmonitor", "hook-command");

        RepositoryEvent repositoryEvent;
        do
        {
            repositoryEvent = await NextAsync(subscription);
        }
        while (!repositoryEvent.Changes.HasFlag(RepositoryChanges.Reopened));

        repositoryEvent.Failure.ShouldNotBeNull().Kind.ShouldBe(WatchFailureKind.WatchLimit);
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

    private static async Task<RepositoryEvent> NextAsync(RepositorySubscription subscription) =>
        await subscription.Events.ReadAsync(Token).AsTask().WaitAsync(EventTimeout, Token);

    /// <summary>Whether a new subscriber finds the repository already watched.</summary>
    private async Task<bool> IsWatchedAsync()
    {
        var before = TimeProvider.System.GetTimestamp();
        await using var subscription = _watchers.Subscribe(_repoId);
        return await subscription.Watching < before;
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(EventTimeout);
        while (!await condition())
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
        }
    }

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

    /// <summary>The events of the operating system, until a limit is reached.</summary>
    private sealed class LimitedWatching : IDirectoryWatching
    {
        public const int WatchLimit = 28;
        public const int InstanceLimit = 24;
        public const long Limit = 8192;

        private readonly SystemDirectoryWatching _system = new();

        /// <summary>The errno of the limit that is reached.</summary>
        public int? Error { get; set; }

        public long Setting { get; set; } = Limit;

        public FileSystemWatcher Create(string directory) =>
            Error is { } error ? throw new IOException("limit reached", error) : _system.Create(directory);

        public string ReadKernelSetting(string setting) => Setting.ToString(CultureInfo.InvariantCulture);
    }
}
