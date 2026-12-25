using System.Security.Cryptography;
using Burl.Core.Git;
using Burl.Core.Repositories;
using Burl.Core.Ssh;
using Microsoft.Extensions.Logging;

namespace Burl.Core.Watching;

/// <summary>
/// Watches a repository that has no local file system (a repository on a server) by asking git again and again:
/// <c>git status</c> for the working tree, index and HEAD, <c>git for-each-ref</c> for the refs. A change between two
/// polls is published. A failed poll never ends the watching: the first one of an outage is logged, and the next
/// successful one opens the repository again and reports everything as changed. Every poll reads the config first, so
/// programs added to it are neutralised before git could run them.
/// </summary>
public sealed partial class PollingRepositoryWatcher : IRepositoryWatcher
{
    private readonly Func<CancellationToken, Task<RepositoryContext>> _current;
    private readonly Func<CancellationToken, Task<RepositoryContext>> _reopen;
    private readonly Action<RepositoryEvent> _publish;
    private readonly TimeSpan _interval;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PollingRepositoryWatcher> _logger;
    private readonly CancellationTokenSource _stopping = new();
    private readonly TaskCompletionSource<long> _watching = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _starting = new();
    private bool _disposed;
    private Task _loop = Task.CompletedTask;
    private Snapshot? _last;
    private bool _failed;

    /// <param name="current">The repository as it is on the server now; opens it again when its config changed.</param>
    /// <param name="reopen">Opens the repository again.</param>
    /// <param name="publish">Receives the notifications, on a thread-pool thread.</param>
    /// <param name="options">The shortest pause between two polls.</param>
    /// <param name="timeProvider">Clock of the polls.</param>
    /// <param name="logger">Logs failed polls.</param>
    public PollingRepositoryWatcher(
        Func<CancellationToken, Task<RepositoryContext>> current,
        Func<CancellationToken, Task<RepositoryContext>> reopen,
        Action<RepositoryEvent> publish,
        WatcherOptions options,
        TimeProvider timeProvider,
        ILogger<PollingRepositoryWatcher> logger)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(reopen);
        ArgumentNullException.ThrowIfNull(publish);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _current = current;
        _reopen = reopen;
        _publish = publish;
        _interval = options.PollInterval;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public Task<long> Watching => _watching.Task;

    /// <summary>A poll does not see that a file listed as changed was changed again.</summary>
    public bool ReportsEveryChange => false;

    public void Start()
    {
        lock (_starting)
        {
            if (!_disposed)
            {
                _loop = Task.Run(() => RunAsync(_stopping.Token));
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_starting)
        {
            _disposed = true;
        }

        await _stopping.CancelAsync();
        _watching.TrySetResult(_timeProvider.GetTimestamp());
        try
        {
            await _loop;
        }
        catch (OperationCanceledException)
        {
        }

        _stopping.Dispose();
    }

    /// <summary>
    /// A pause is never shorter than the poll before it, so a slow server works for Burl at most half of the time. One
    /// that did not answer did not work.
    /// </summary>
    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            var started = _timeProvider.GetTimestamp();
            var answered = await PollAsync(cancellationToken);
            _watching.TrySetResult(_timeProvider.GetTimestamp());
            var took = _timeProvider.GetElapsedTime(started);
            await Task.Delay(answered && took > _interval ? took : _interval, _timeProvider, cancellationToken);
        }
    }

    /// <returns>False when the server could not be reached.</returns>
    private async Task<bool> PollAsync(CancellationToken cancellationToken)
    {
        RepositoryContext? repository = null;
        Snapshot current;
        try
        {
            repository = await (_failed ? _reopen(cancellationToken) : _current(cancellationToken));
            current = await Snapshot.TakeAsync(repository, cancellationToken);
        }
        catch (RepositoryNotFoundException)
        {
            return true;
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            return true;
        }
        catch (Exception ex)
        {
            if (!_failed)
            {
                LogPollFailed(_logger, ex, repository?.Location);
            }

            _failed = true;
            return ex is not SshConnectionException;
        }

        var changes = _failed ? RepositoryChanges.All : _last is { } last ? current.ChangesSince(last) : RepositoryChanges.None;
        _last = current;
        _failed = false;
        if (changes != RepositoryChanges.None)
        {
            _publish(new RepositoryEvent(changes, _timeProvider.GetTimestamp()));
        }

        return true;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Polling the repository {Repository} failed")]
    private static partial void LogPollFailed(ILogger logger, Exception exception, string? repository);

    private sealed record Snapshot(string Head, string Status, string Refs)
    {
        private static readonly byte[] HeadOid = "# branch.oid "u8.ToArray();
        private static readonly byte[] HeadName = "# branch.head "u8.ToArray();

        public static async Task<Snapshot> TakeAsync(RepositoryContext repository, CancellationToken cancellationToken)
        {
            var status = repository.Runner.RunAsync(
                repository.Request("status", "--porcelain=v2", "-z", "--branch", "--untracked-files=normal"),
                cancellationToken);
            var refs = repository.Runner.RunAsync(
                repository.Request("for-each-ref", "--format=%(refname)%00%(objectname)%00%(upstream)%00%(worktreepath)"),
                cancellationToken);
            await Task.WhenAll(status, refs);
            using var head = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var rest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var output = status.Result.StandardOutput.Span;
            while (!output.IsEmpty)
            {
                var end = output.IndexOf((byte)0);
                var record = end < 0 ? output : output[..(end + 1)];
                (record.StartsWith(HeadOid) || record.StartsWith(HeadName) ? head : rest).AppendData(record);
                output = output[record.Length..];
            }

            return new Snapshot(
                Convert.ToHexString(head.GetHashAndReset()),
                Convert.ToHexString(rest.GetHashAndReset()),
                Convert.ToHexString(SHA256.HashData(refs.Result.StandardOutput.Span)));
        }

        public RepositoryChanges ChangesSince(Snapshot previous) =>
            (Head == previous.Head ? RepositoryChanges.None : RepositoryChanges.Head | RepositoryChanges.Status)
            | (Status == previous.Status ? RepositoryChanges.None : RepositoryChanges.Status)
            | (Refs == previous.Refs ? RepositoryChanges.None : RepositoryChanges.Refs);
    }
}
