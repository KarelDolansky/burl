using System.Text;
using Burl.Core.Git;
using Burl.Core.Repositories;
using Microsoft.Extensions.Logging;

namespace Burl.Core.Watching;

/// <summary>
/// Watches the working tree and the git directories of one repository and reports what changed, debounced. Changed
/// working-tree paths count only when git does not ignore them (<c>git check-ignore</c>, run through the
/// repository's current runner, so its trust decision applies).
/// </summary>
public sealed partial class RepositoryWatcher : IRepositoryWatcher
{
    private const int WindowsBufferBytes = 64 * 1024;

    private readonly Func<RepositoryContext> _repository;
    private readonly Action<RepositoryEvent> _publish;
    private readonly WatcherOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<RepositoryWatcher> _logger;
    private readonly WatchedLocations _locations;
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly Lock _lock = new();
    private readonly HashSet<string> _paths = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stopping = new();
    private readonly ITimer _timer;
    private RepositoryChanges _pending;
    private bool _tooManyPaths;
    private long _burstStarted;
    private bool _failed;
    private bool _disposed;
    private Task _flushes = Task.CompletedTask;

    /// <param name="repository">The repository's current context; it changes when the repository is reopened.</param>
    /// <param name="publish">Receives the notifications, on a thread-pool thread.</param>
    /// <param name="options">Debounce and limits.</param>
    /// <param name="timeProvider">Clock of the debounce.</param>
    /// <param name="logger">Logs failures of the ignore check and of watching.</param>
    public RepositoryWatcher(
        Func<RepositoryContext> repository,
        Action<RepositoryEvent> publish,
        WatcherOptions options,
        TimeProvider timeProvider,
        ILogger<RepositoryWatcher> logger)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(publish);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _repository = repository;
        _publish = publish;
        _options = options;
        _timeProvider = timeProvider;
        _logger = logger;
        _locations = WatchedLocations.Of(repository());
        _timer = timeProvider.CreateTimer(_ => Flush(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Starts watching. A failure is published as a <see cref="WatchFailure"/>, not thrown.</summary>
    public void Start()
    {
        try
        {
            foreach (var root in _locations.Roots)
            {
                var watcher = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
                        | NotifyFilters.Size | NotifyFilters.Attributes,
                };
                if (OperatingSystem.IsWindows())
                {
                    watcher.InternalBufferSize = WindowsBufferBytes;
                }

                watcher.Created += OnChanged;
                watcher.Changed += OnChanged;
                watcher.Deleted += OnChanged;
                watcher.Renamed += OnRenamed;
                watcher.Error += OnError;
                _watchers.Add(watcher);
                watcher.EnableRaisingEvents = true;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Fail(e);
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task flushes;
        lock (_lock)
        {
            _disposed = true;
            flushes = _flushes;
        }

        await _stopping.CancelAsync();
        foreach (var watcher in _watchers)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
        }

        await _timer.DisposeAsync();
        await flushes;
        _stopping.Dispose();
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
        lock (_lock)
        {
            if (_failed)
            {
                return;
            }

            _failed = true;
        }

        LogWatchFailed(_logger, exception, _locations.Display);
        foreach (var watcher in _watchers)
        {
            watcher.EnableRaisingEvents = false;
        }

        _publish(new RepositoryEvent(RepositoryChanges.All, WatchFailure.From(exception, WatchFailure.ReadKernelSetting)));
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

            string[] paths = changes.HasFlag(RepositoryChanges.Status) ? [] : [.. _paths];
            _pending = RepositoryChanges.None;
            _paths.Clear();
            _tooManyPaths = false;
            _flushes = _flushes.ContinueWith(_ => NotifyAsync(changes, paths), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        }
    }

    /// <summary>Publishes the changes once the ignore check has run. Never throws.</summary>
    private async Task NotifyAsync(RepositoryChanges changes, string[] paths)
    {
        var stopping = _stopping.Token;
        try
        {
            if (paths.Length > 0 && await AnyNotIgnoredAsync(paths, stopping))
            {
                changes |= RepositoryChanges.Status;
            }

            if (changes != RepositoryChanges.None && !stopping.IsCancellationRequested)
            {
                _publish(new RepositoryEvent(changes));
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
        catch (RepositoryNotFoundException)
        {
        }
    }

    /// <summary>Whether git does not ignore at least one of the paths. A failed check counts as a change.</summary>
    private async Task<bool> AnyNotIgnoredAsync(string[] paths, CancellationToken cancellationToken)
    {
        var repository = _repository();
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Watching {Repository} failed")]
    private static partial void LogWatchFailed(ILogger logger, Exception exception, string repository);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Ignore check in {Repository} failed; reporting a status change")]
    private static partial void LogIgnoreCheckFailed(ILogger logger, Exception exception, string repository);
}
