using System.Collections.Concurrent;
using System.Threading.Channels;
using Burl.Core.Git;
using Burl.Core.Watching;
using Burl.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Burl.Core.Tests.Watching;

public sealed class PollingRepositoryWatcherTests : IDisposable
{
    private const int Polls = 4;

    private readonly TestRepository _repository = TestRepository.Create();
    private readonly string _linked = Path.Combine(Path.GetTempPath(), "burl-linked-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new();

    public void Dispose()
    {
        _repository.Dispose();
        TestDirectory.Delete(_linked);
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(2, 3)]
    [InlineData(10, 10)]
    public async Task PausesForTheIntervalAndAtLeastAsLongAsThePollTook(int pollSeconds, int pauseSeconds)
    {
        await using var opened = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var runner = new SlowRunner(_time, TimeSpan.FromSeconds(pollSeconds));
        await using var watcher = new PollingRepositoryWatcher(
            _ => Task.FromResult(opened with { Runner = runner }),
            _ => Task.FromResult(opened with { Runner = runner }),
            _ => { },
            new WatcherOptions { PollInterval = TimeSpan.FromSeconds(3) },
            _time,
            NullLogger<PollingRepositoryWatcher>.Instance);

        watcher.Start();
        while (runner.Ended.Count < Polls)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(5), TestContext.Current.CancellationToken);
            _time.Advance(TimeSpan.FromMilliseconds(500));
        }

        var pauses = runner.Started.Skip(1).Zip(runner.Ended, (next, ended) => next - ended);
        pauses.ShouldAllBe(pause => pause >= TimeSpan.FromSeconds(pauseSeconds));
    }

    [Fact]
    public async Task ABranchCheckedOutInAnotherWorktreeIsAChangeOfTheRefs()
    {
        _repository.WriteFile("a.txt", "one\n").Commit("Initial");
        _repository.Git("branch", "topic");
        await using var opened = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var events = Channel.CreateUnbounded<RepositoryEvent>();
        await using var watcher = new PollingRepositoryWatcher(
            _ => Task.FromResult(opened),
            _ => Task.FromResult(opened),
            repositoryEvent => events.Writer.TryWrite(repositoryEvent),
            new WatcherOptions { PollInterval = TimeSpan.FromMilliseconds(50) },
            TimeProvider.System,
            NullLogger<PollingRepositoryWatcher>.Instance);
        watcher.Start();
        await watcher.Watching;

        _repository.Git("worktree", "add", "--quiet", _linked, "topic");

        var reported = await events.Reader.ReadAsync(TestContext.Current.CancellationToken);
        reported.Changes.ShouldBe(RepositoryChanges.Refs);
    }

    /// <summary>A server whose <c>git status</c> takes <paramref name="duration"/> on the clock of the test.</summary>
    private sealed class SlowRunner(FakeTimeProvider time, TimeSpan duration) : IGitRunner
    {
        public ConcurrentQueue<DateTimeOffset> Started { get; } = [];

        public ConcurrentQueue<DateTimeOffset> Ended { get; } = [];

        public Task<GitResult> RunAsync(GitRequest request, CancellationToken cancellationToken)
        {
            if (request.Subcommand == "status")
            {
                Started.Enqueue(time.GetUtcNow());
                time.Advance(duration);
            }
            else
            {
                Ended.Enqueue(time.GetUtcNow());
            }

            return Task.FromResult(new GitResult(0, ReadOnlyMemory<byte>.Empty, string.Empty));
        }

        public Task<GitResult> RunStreamingAsync(GitRequest request, Func<Stream, CancellationToken, Task> readOutput, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<GitResult> RunInteractiveAsync(GitRequest request, Func<Stream, Stream, CancellationToken, Task> session, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
