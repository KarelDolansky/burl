using Microsoft.Extensions.Options;

namespace Burl.Core.Git;

/// <summary>
/// Requests to one kind of <c>git cat-file</c>, one at a time; its process starts with the first one and ends when no
/// other followed for the idle limit.
/// </summary>
internal sealed class CatFileSession : IAsyncDisposable
{
    private readonly IGitRunner _runner;
    private readonly string _repositoryPath;
    private readonly bool _withContent;
    private readonly IOptions<GitOptions> _options;
    private readonly TimeSpan _idleLimit;
    private readonly ITimer _idle;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CatFileProcess? _process;
    private Task _ended = Task.CompletedTask;
    private bool _isRetired;
    private bool _disposed;

    public CatFileSession(IGitRunner runner, string repositoryPath, bool withContent, IOptions<GitOptions> options, TimeSpan idleLimit, TimeProvider time)
    {
        _runner = runner;
        _repositoryPath = repositoryPath;
        _withContent = withContent;
        _options = options;
        _idleLimit = idleLimit;
        _idle = time.CreateTimer(_ => EndIdle(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    public async Task<T?> RunAsync<T>(string objectName, Func<CatFileProcess, CancellationToken, Task<T?>> request, CancellationToken cancellationToken)
        where T : class
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, typeof(GitObjectReader));
            var timeout = _options.Value.DefaultTimeout;
            if (objectName.StartsWith(':'))
            {
                Replace(process => process.DisposeAsync().AsTask());
            }

            // A reused process that fails gets one fresh replacement: it may have exited since the previous request.
            for (var attempt = 1; ; attempt++)
            {
                var reused = _process is not null;
                var process = _process ??= new CatFileProcess(_runner, _repositoryPath, _withContent);

                using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutSource.CancelAfter(timeout);
                try
                {
                    return await request(process, timeoutSource.Token);
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    // The position in the process output is unknown after any failure.
                    Discard();

                    if (timeoutSource.IsCancellationRequested)
                    {
                        throw new GitTimeoutException($"git cat-file did not answer within {timeout.TotalSeconds:0.#} s and was stopped.");
                    }

                    if (reused && attempt == 1)
                    {
                        continue;
                    }

                    throw;
                }
                catch (OperationCanceledException)
                {
                    Discard();
                    throw;
                }
            }
        }
        finally
        {
            if (_isRetired)
            {
                Replace(process => process.DisposeAsync().AsTask());
            }
            else
            {
                _idle.Change(_idleLimit, Timeout.InfiniteTimeSpan);
            }

            _gate.Release();
        }
    }

    /// <summary>Ends the process now, and from now on after every request.</summary>
    public async Task RetireAsync()
    {
        await _gate.WaitAsync();
        try
        {
            _isRetired = true;
            Replace(process => process.DisposeAsync().AsTask());
            await _ended;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            await _idle.DisposeAsync();
            await Task.WhenAll(_process?.DisposeAsync().AsTask() ?? Task.CompletedTask, _ended);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void EndIdle()
    {
        // A request that is running starts the time again when it ends.
        if (!_gate.Wait(0))
        {
            return;
        }

        try
        {
            Replace(process => process.DisposeAsync().AsTask());
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Kills the process in the background, so the next request does not wait for its end.</summary>
    private void Discard() => Replace(process => process.KillAsync());

    /// <summary>Lets the next request start a new process, and ends the current one in the background.</summary>
    private void Replace(Func<CatFileProcess, Task> end)
    {
        var replaced = _process;
        _process = null;
        if (replaced is not null)
        {
            var ended = end(replaced);
            _ended = _ended.IsCompleted ? ended : Task.WhenAll(_ended, ended);
        }
    }
}
