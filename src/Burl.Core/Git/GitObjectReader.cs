using Microsoft.Extensions.Options;

namespace Burl.Core.Git;

/// <summary>
/// Reads objects of one repository through two long-lived <c>git cat-file</c> processes (<c>--batch-check</c> for
/// type and size, <c>--batch</c> for content) instead of one process per object. Requests are serialised; a process
/// that fails, exits or whose answer is abandoned is killed and replaced on the next request. Blob contents are cached by object id.
/// </summary>
/// <remarks>
/// git reads the index once per process, so a name in the index (<c>:path</c>, <c>:2:path</c>) always gets a new
/// process; objects and refs are looked up again for every request.
/// </remarks>
public sealed class GitObjectReader : IAsyncDisposable
{
    private readonly IGitRunner _runner;
    private readonly string _repositoryPath;
    private readonly GitObjectCache _cache;
    private readonly IOptions<GitOptions> _options;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CatFileProcess? _check;
    private CatFileProcess? _content;
    private Task _ended = Task.CompletedTask;
    private bool _disposed;

    public GitObjectReader(IGitRunner runner, string repositoryPath, GitObjectCache cache, IOptions<GitOptions> options)
    {
        _runner = runner;
        _repositoryPath = repositoryPath;
        _cache = cache;
        _options = options;
    }

    /// <summary>Type and size of an object (any revision expression git accepts, for example <c>HEAD:src/a.txt</c>).</summary>
    /// <returns>The object, or <see langword="null"/> when it does not exist.</returns>
    public async Task<GitObjectInfo?> GetInfoAsync(string objectName, CancellationToken cancellationToken)
    {
        ValidateName(objectName);
        if (_cache.TryGet(objectName, out var cached))
        {
            return new GitObjectInfo(objectName, "blob", cached.Length);
        }

        return await RunAsync(objectName, withContent: false, (process, ct) => process.RequestAsync(objectName, ct), cancellationToken);
    }

    /// <summary>An object with its content.</summary>
    /// <returns>The object, or <see langword="null"/> when it does not exist.</returns>
    /// <exception cref="GitObjectTooLargeException">The object is larger than <see cref="GitOptions.MaxObjectBytes"/>.</exception>
    public async Task<GitObject?> ReadAsync(string objectName, CancellationToken cancellationToken)
    {
        ValidateName(objectName);
        if (_cache.TryGet(objectName, out var cached))
        {
            return new GitObject(new GitObjectInfo(objectName, "blob", cached.Length), cached);
        }

        var limit = _options.Value.MaxObjectBytes;
        var result = await RunAsync(
            objectName,
            withContent: true,
            async (process, ct) =>
            {
                var info = await process.RequestAsync(objectName, ct);
                if (info is null)
                {
                    return null;
                }

                if (info.IsSubmodule)
                {
                    return new Read(info, []);
                }

                if (info.Size > limit)
                {
                    await process.SkipContentAsync(info, ct);
                    return new Read(info, null);
                }

                return new Read(info, await process.ReadContentAsync(info, ct));
            },
            cancellationToken);

        if (result is null)
        {
            return null;
        }

        if (result.Content is null)
        {
            throw new GitObjectTooLargeException(result.Info, limit);
        }

        if (result.Info.IsBlob)
        {
            _cache.Add(result.Info.ObjectId, result.Content);
        }

        return new GitObject(result.Info, result.Content);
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
            await Task.WhenAll(
                _check?.DisposeAsync().AsTask() ?? Task.CompletedTask,
                _content?.DisposeAsync().AsTask() ?? Task.CompletedTask,
                _ended);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<T?> RunAsync<T>(string objectName, bool withContent, Func<CatFileProcess, CancellationToken, Task<T?>> request, CancellationToken cancellationToken)
        where T : class
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var timeout = _options.Value.DefaultTimeout;
            if (objectName.StartsWith(':'))
            {
                Replace(withContent, process => process.DisposeAsync().AsTask());
            }

            // A reused process that fails gets one fresh replacement: it may have exited since the previous request.
            for (var attempt = 1; ; attempt++)
            {
                var reused = (withContent ? _content : _check) is not null;
                var process = withContent
                    ? _content ??= new CatFileProcess(_runner, _repositoryPath, withContent: true)
                    : _check ??= new CatFileProcess(_runner, _repositoryPath, withContent: false);

                using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutSource.CancelAfter(timeout);
                try
                {
                    return await request(process, timeoutSource.Token);
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                    // The position in the process output is unknown after any failure.
                    Discard(withContent);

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
                    Discard(withContent);
                    throw;
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Kills the process in the background, so the next request does not wait for its end.</summary>
    private void Discard(bool withContent) => Replace(withContent, process => process.KillAsync());

    /// <summary>Lets the next request start a new process, and ends the current one in the background.</summary>
    private void Replace(bool withContent, Func<CatFileProcess, Task> end)
    {
        var replaced = withContent ? _content : _check;
        if (withContent)
        {
            _content = null;
        }
        else
        {
            _check = null;
        }

        if (replaced is not null)
        {
            var ended = end(replaced);
            _ended = _ended.IsCompleted ? ended : Task.WhenAll(_ended, ended);
        }
    }

    private static void ValidateName(string objectName)
    {
        ArgumentException.ThrowIfNullOrEmpty(objectName);
        if (objectName.AsSpan().IndexOfAny('\n', '\r') >= 0)
        {
            // cat-file reads one name per line; a line break would smuggle in a second request.
            throw new ArgumentException("An object name cannot contain line breaks.", nameof(objectName));
        }
    }

    private sealed record Read(GitObjectInfo Info, byte[]? Content);
}
