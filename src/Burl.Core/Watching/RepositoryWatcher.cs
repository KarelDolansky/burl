using System.Text;
using Burl.Core.Files;
using Burl.Core.Git;
using Burl.Core.Repositories;
using Microsoft.Extensions.Logging;

namespace Burl.Core.Watching;

/// <summary>
/// Watches the working tree and the git directories of one repository and reports what changed, debounced. Changed
/// working-tree paths count only when git does not ignore them (<c>git check-ignore</c>, run through the
/// repository's current runner, so its trust decision applies). File-system events follow a directory, not its path, so
/// the watcher also looks in intervals whether another repository took its place; opening that one again ends this watcher.
/// So does opening the repository again once a limit that ended the watching no longer stands in the way.
/// </summary>
public sealed partial class RepositoryWatcher : IRepositoryWatcher
{
    private const int WindowsBufferBytes = 64 * 1024;

    /// <summary>Far more than a start takes on a drive that answers.</summary>
    private static readonly TimeSpan StartLimit = TimeSpan.FromSeconds(1);

    private readonly Func<CancellationToken, Task<RepositoryContext>> _current;
    private readonly Func<CancellationToken, Task<RepositoryContext>> _reopen;
    private readonly Action<RepositoryEvent> _publish;
    private readonly IDirectoryWatching _directories;
    private readonly WatcherOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<RepositoryWatcher> _logger;
    private readonly WatchedLocations _locations;
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly Lock _lock = new();
    private readonly HashSet<string> _paths = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stopping = new();
    private readonly TaskCompletionSource<long> _watching = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ITimer _timer;
    private RepositoryChanges _pending;
    private bool _tooManyPaths;
    private long _burstStarted;
    private long _changedAt;
    private bool _complete;
    private bool _failed;
    private WatchFailure? _failure;
    private bool _disposed;
    private Task _flushes = Task.CompletedTask;
    private Task _checks = Task.CompletedTask;
    private Task _start = Task.CompletedTask;

    /// <param name="repository">The repository to watch.</param>
    /// <param name="current">The repository as it is on disk now; opens it again when it changed.</param>
    /// <param name="reopen">Opens the repository again.</param>
    /// <param name="publish">Receives the notifications, on a thread-pool thread.</param>
    /// <param name="directories">The file-system events.</param>
    /// <param name="options">Debounce, limits and the interval of the checks.</param>
    /// <param name="timeProvider">Clock of the debounce and the checks.</param>
    /// <param name="logger">Logs failures of the ignore check and of watching.</param>
    public RepositoryWatcher(
        RepositoryContext repository,
        Func<CancellationToken, Task<RepositoryContext>> current,
        Func<CancellationToken, Task<RepositoryContext>> reopen,
        Action<RepositoryEvent> publish,
        IDirectoryWatching directories,
        WatcherOptions options,
        TimeProvider timeProvider,
        ILogger<RepositoryWatcher> logger)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(reopen);
        ArgumentNullException.ThrowIfNull(publish);
        ArgumentNullException.ThrowIfNull(directories);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _current = current;
        _reopen = reopen;
        _publish = publish;
        _directories = directories;
        _options = options;
        _timeProvider = timeProvider;
        _logger = logger;
        _locations = WatchedLocations.Of(repository);
        _timer = timeProvider.CreateTimer(_ => Flush(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public Task<long> Watching => _watching.Task;

    public bool ReportsEveryChange
    {
        get
        {
            lock (_lock)
            {
                return _complete && !_failed;
            }
        }
    }

    /// <summary>
    /// Starts watching in the background, unless the watcher was disposed meanwhile: a drive that does not answer blocks
    /// the start until it is back. A failure is published as a <see cref="WatchFailure"/>, not thrown.
    /// </summary>
    public void Start()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _checks = Task.Run(() => CheckAsync(_stopping.Token));
            _start = BlockingThreads.Shared.RunAsync(WatchRoots);
        }
    }

    /// <summary>
    /// Afterwards nothing holds the directories, unless the start is still blocked: it is not waited for, and ends what
    /// it started once it goes on.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        Task flushes;
        FileSystemWatcher[] watchers;
        lock (_lock)
        {
            _disposed = true;
            flushes = _flushes;
            watchers = [.. _watchers];
        }

        await _stopping.CancelAsync();
        _watching.TrySetResult(_timeProvider.GetTimestamp());
        await _start.WaitAsync(StartLimit).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        foreach (var watcher in watchers)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }

        await _timer.DisposeAsync();
        await flushes;
        await _checks;
        _stopping.Dispose();
    }

    private void WatchRoots()
    {
        try
        {
            foreach (var root in _locations.Roots)
            {
                Watch(root);
            }

            var complete = _locations.Roots.All(ChangeNotifications.AreComplete);
            lock (_lock)
            {
                _complete = complete;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Fail(e);
        }
        finally
        {
            _watching.TrySetResult(_timeProvider.GetTimestamp());
        }
    }

    private void Watch(string root)
    {
        var watcher = _directories.Create(root);
        watcher.IncludeSubdirectories = true;
        watcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
            | NotifyFilters.Size | NotifyFilters.Attributes;
        if (OperatingSystem.IsWindows())
        {
            watcher.InternalBufferSize = WindowsBufferBytes;
        }

        watcher.Created += OnChanged;
        watcher.Changed += OnChanged;
        watcher.Deleted += OnChanged;
        watcher.Renamed += OnRenamed;
        watcher.Error += OnError;
        var isUsed = false;
        try
        {
            watcher.EnableRaisingEvents = true;
            lock (_lock)
            {
                isUsed = !_disposed && !_failed;
                if (isUsed)
                {
                    _watchers.Add(watcher);
                }
            }
        }
        finally
        {
            if (!isUsed)
            {
                watcher.Dispose();
            }
        }
    }

    /// <summary>
    /// Looks in intervals whether the repository is still the watched one. While it is missing the views hear about it
    /// once; when it is back it is opened again, because the events of the old directory have ended. Opening it again
    /// brings a new watcher, so the checks of this one end. Never throws.
    /// </summary>
    private async Task CheckAsync(CancellationToken stopping)
    {
        var missing = false;
        using var timer = new PeriodicTimer(_options.PollInterval, _timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stopping))
            {
                try
                {
                    if (missing || CanWatchAgain())
                    {
                        await _reopen(stopping);
                        return;
                    }

                    await _current(stopping);
                }
                catch (Exception e) when (e is not (OperationCanceledException or RepositoryNotFoundException))
                {
                    if (!missing)
                    {
                        LogMissing(_logger, e, _locations.Display);
                        _publish(new RepositoryEvent(RepositoryChanges.All, _timeProvider.GetTimestamp()));
                    }

                    missing = true;
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
        catch (RepositoryNotFoundException)
        {
        }
    }

    /// <summary>
    /// Whether the limit that ended the watching no longer stands in the way. An instance can be tried out for next to
    /// nothing; trying out the watches would take those of the other programs, so their limit must have been raised.
    /// </summary>
    private bool CanWatchAgain()
    {
        WatchFailure? failure;
        lock (_lock)
        {
            failure = _failure;
        }

        return failure?.Kind switch
        {
            WatchFailureKind.InstanceLimit => HasFreeInstances(),
            WatchFailureKind.WatchLimit => failure.IsLimitRaised(_directories.ReadKernelSetting),
            _ => false,
        };
    }

    private bool HasFreeInstances()
    {
        var tried = new List<FileSystemWatcher>();
        try
        {
            foreach (var root in _locations.Roots)
            {
                var watcher = _directories.Create(root);
                tried.Add(watcher);
                watcher.EnableRaisingEvents = true;
            }

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
        finally
        {
            foreach (var watcher in tried)
            {
                watcher.Dispose();
            }
        }
    }

    private void OnChanged(object sender, FileSystemEventArgs e) => Record(e.FullPath);

    private void OnRenamed(object sender, RenamedEventArgs e)
    {
        Record(e.OldFullPath);
        Record(e.FullPath);
    }

    private void OnError(object sender, ErrorEventArgs e)
    {
        var exception = e.GetException();
        if (exception is InternalBufferOverflowException)
        {
            LogOverflow(_logger, _locations.Display);
            Add(RepositoryChanges.All, null);
            return;
        }

        Fail(exception);
    }

    private void Fail(Exception exception)
    {
        FileSystemWatcher[] watchers;
        lock (_lock)
        {
            if (_failed || _disposed)
            {
                return;
            }

            _failed = true;
            watchers = [.. _watchers];
        }

        foreach (var watcher in watchers)
        {
            watcher.EnableRaisingEvents = false;
        }

        if (!_locations.Roots.All(Directory.Exists))
        {
            // The repository was deleted, which the checks report.
            return;
        }

        LogWatchFailed(_logger, exception, _locations.Display);
        var failure = WatchFailure.From(exception, _directories.ReadKernelSetting);
        lock (_lock)
        {
            _failure = failure;
        }

        _publish(new RepositoryEvent(RepositoryChanges.All, _timeProvider.GetTimestamp(), failure));
    }

    private void Record(string? fullPath)
    {
        if (fullPath is null)
        {
            return;
        }

        var (changes, workingTreePath) = _locations.Classify(fullPath);
        Add(changes, workingTreePath);
    }

    private void Add(RepositoryChanges changes, string? workingTreePath)
    {
        if (changes == RepositoryChanges.None && workingTreePath is null)
        {
            return;
        }

        lock (_lock)
        {
            var now = _timeProvider.GetTimestamp();
            if (_pending == RepositoryChanges.None && _paths.Count == 0 && !_tooManyPaths)
            {
                _burstStarted = now;
            }

            _changedAt = now;
            _pending |= changes;
            if (workingTreePath is not null && !_tooManyPaths && !_pending.HasFlag(RepositoryChanges.Status))
            {
                _paths.Add(workingTreePath);
                if (_paths.Count > _options.MaxCheckedPaths)
                {
                    _tooManyPaths = true;
                    _paths.Clear();
                }
            }

            var remaining = _options.MaxDelay - _timeProvider.GetElapsedTime(_burstStarted, now);
            var due = remaining < _options.Debounce ? remaining : _options.Debounce;
            _timer.Change(due > TimeSpan.Zero ? due : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Takes the pending changes and queues their notification after the previous one (one at a time).</summary>
    private void Flush()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            var changes = _pending;
            if (_tooManyPaths)
            {
                changes |= RepositoryChanges.Status;
            }

            var changedAt = _changedAt;
            string[] paths = changes.HasFlag(RepositoryChanges.Status) ? [] : [.. _paths];
            _pending = RepositoryChanges.None;
            _paths.Clear();
            _tooManyPaths = false;
            _flushes = _flushes.ContinueWith(_ => NotifyAsync(changes, paths, changedAt), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        }
    }

    /// <summary>Publishes the changes once the ignore check has run. Never throws.</summary>
    private async Task NotifyAsync(RepositoryChanges changes, string[] paths, long changedAt)
    {
        var stopping = _stopping.Token;
        try
        {
            if (await TryGetCurrentAsync(stopping) is not { } repository)
            {
                changes = RepositoryChanges.All;
                changedAt = _timeProvider.GetTimestamp();
            }
            else if (paths.Length > 0 && await AnyNotIgnoredAsync(repository, paths, stopping))
            {
                changes |= RepositoryChanges.Status;
            }

            if (changes != RepositoryChanges.None && !stopping.IsCancellationRequested)
            {
                _publish(new RepositoryEvent(changes, changedAt));
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
        catch (RepositoryNotFoundException)
        {
        }
    }

    /// <summary>The repository as it is now, or null while it is missing or cannot be opened.</summary>
    private async Task<RepositoryContext?> TryGetCurrentAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _current(cancellationToken);
        }
        catch (Exception e) when (e is not (OperationCanceledException or RepositoryNotFoundException))
        {
            return null;
        }
    }

    /// <summary>Whether git does not ignore at least one of the paths. A failed check counts as a change.</summary>
    private async Task<bool> AnyNotIgnoredAsync(RepositoryContext repository, string[] paths, CancellationToken cancellationToken)
    {
        var input = new MemoryStream(Encoding.UTF8.GetBytes(string.Join('\0', paths) + "\0"));
        try
        {
            var result = await repository.Runner.RunAsync(
                repository.Request("check-ignore", "--stdin", "-z") with
                {
                    StandardInput = input,
                    SuccessExitCodes = new HashSet<int> { 0, 1 },
                },
                cancellationToken);
            var ignored = Encoding.UTF8.GetString(result.StandardOutput.Span)
                .Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .ToHashSet(StringComparer.Ordinal);
            return paths.Any(p => !ignored.Contains(p));
        }
        catch (GitException e)
        {
            LogIgnoreCheckFailed(_logger, e, _locations.Display);
            return true;
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Event buffer overflow while watching {Repository}; refreshing everything")]
    private static partial void LogOverflow(ILogger logger, string repository);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Repository} is missing or cannot be opened; waiting for it")]
    private static partial void LogMissing(ILogger logger, Exception exception, string repository);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Watching {Repository} failed")]
    private static partial void LogWatchFailed(ILogger logger, Exception exception, string repository);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Ignore check in {Repository} failed; reporting a status change")]
    private static partial void LogIgnoreCheckFailed(ILogger logger, Exception exception, string repository);
}
