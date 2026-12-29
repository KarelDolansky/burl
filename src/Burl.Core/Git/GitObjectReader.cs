using Microsoft.Extensions.Options;

namespace Burl.Core.Git;

/// <summary>
/// Reads objects of one repository through two long-lived <c>git cat-file</c> processes (<c>--batch-check</c> for
/// type and size, <c>--batch</c> for content) instead of one process per object. Requests to one process are serialised;
/// a process that fails, exits or whose answer is abandoned is killed and replaced on the next request. Blob contents
/// are cached by object id.
/// </summary>
/// <remarks>
/// git reads the index once per process, so a name in the index (<c>:path</c>, <c>:2:path</c>) always gets a new
/// process; objects and refs are looked up again for every request. A process keeps the packs it read from open, which on
/// Windows stops <c>git gc</c> from deleting them, so it ends when it was not used for a while.
/// </remarks>
public sealed class GitObjectReader : IAsyncDisposable
{
    private readonly GitObjectCache _cache;
    private readonly IOptions<GitOptions> _options;
    private readonly CatFileSession _check;
    private readonly CatFileSession _content;

    /// <param name="runner">Runs git in the repository.</param>
    /// <param name="repositoryPath">Directory git runs in.</param>
    /// <param name="cache">Blob contents of all open repositories.</param>
    /// <param name="options">Limits.</param>
    /// <param name="idleLimit">How long an unused process waits for the next request; <see cref="Timeout.InfiniteTimeSpan"/> keeps it running.</param>
    /// <param name="time">Measures <paramref name="idleLimit"/>.</param>
    public GitObjectReader(
        IGitRunner runner,
        string repositoryPath,
        GitObjectCache cache,
        IOptions<GitOptions> options,
        TimeSpan idleLimit,
        TimeProvider time)
    {
        _cache = cache;
        _options = options;
        _check = new CatFileSession(runner, repositoryPath, withContent: false, options, idleLimit, time);
        _content = new CatFileSession(runner, repositoryPath, withContent: true, options, idleLimit, time);
    }

    /// <summary>Type and size of an object (any revision expression git accepts, for example <c>HEAD:src/a.txt</c>).</summary>
    /// <returns>The object, or <see langword="null"/> when it does not exist.</returns>
    /// <exception cref="ObjectDisposedException">The reader was disposed.</exception>
    public async Task<GitObjectInfo?> GetInfoAsync(string objectName, CancellationToken cancellationToken)
    {
        ValidateName(objectName);
        if (_cache.TryGet(objectName, out var cached))
        {
            return new GitObjectInfo(objectName, "blob", cached.Length);
        }

        return await _check.RunAsync(objectName, (process, ct) => process.RequestAsync(objectName, ct), cancellationToken);
    }

    /// <summary>An object with its content.</summary>
    /// <returns>The object, or <see langword="null"/> when it does not exist.</returns>
    /// <exception cref="GitObjectTooLargeException">The object is larger than <see cref="GitOptions.MaxObjectBytes"/>.</exception>
    /// <exception cref="ObjectDisposedException">The reader was disposed.</exception>
    public async Task<GitObject?> ReadAsync(string objectName, CancellationToken cancellationToken)
    {
        ValidateName(objectName);
        if (_cache.TryGet(objectName, out var cached))
        {
            return new GitObject(new GitObjectInfo(objectName, "blob", cached.Length), cached);
        }

        var limit = _options.Value.MaxObjectBytes;
        var result = await _content.RunAsync(
            objectName,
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

    /// <summary>
    /// Keeps no process waiting any more. What has begun may still read, with a process of its own for every object: a write must not
    /// stop half way because the repository was closed or opened again.
    /// </summary>
    public Task RetireAsync() => Task.WhenAll(_check.RetireAsync(), _content.RetireAsync());

    public async ValueTask DisposeAsync() =>
        await Task.WhenAll(_check.DisposeAsync().AsTask(), _content.DisposeAsync().AsTask());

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
