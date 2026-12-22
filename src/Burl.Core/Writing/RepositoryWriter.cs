using System.Collections.Concurrent;
using Burl.Core.Repositories;
using Burl.Core.Trust;

namespace Burl.Core.Writing;

/// <summary>
/// Runs operations that change a repository: one at a time per repository (all worktrees share refs), and only when
/// the repository, as it is at that moment, allows writes (<see cref="TrustAssessment.AllowsWrites"/>). Hooks added or
/// trust revoked since the repository was opened are seen before the next write.
/// </summary>
public sealed class RepositoryWriter(RepositoryTrust trust)
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    /// <summary>
    /// Runs a local write. It is cancellable only until it starts: git stopped in the middle would leave its lock file
    /// and half of its changes behind, so <paramref name="write"/> gets a token that is never cancelled.
    /// </summary>
    /// <exception cref="WritesNotAllowedException">The repository defines programs and is not trusted.</exception>
    /// <exception cref="RemoteRepositoryReadOnlyException">The repository was opened over SSH.</exception>
    public Task<T> RunAsync<T>(
        RepositoryContext repository,
        Func<WriteSession, CancellationToken, Task<T>> write,
        CancellationToken cancellationToken) =>
        RunCoreAsync(repository, write, cancellationToken, CancellationToken.None);

    /// <inheritdoc cref="RunAsync{T}"/>
    public Task RunAsync(RepositoryContext repository, Func<WriteSession, CancellationToken, Task> write, CancellationToken cancellationToken) =>
        RunAsync(repository, WithoutResult(write), cancellationToken);

    /// <summary>Runs a write that waits for another machine (a fetch, pull or push) and stays cancellable all the time.</summary>
    /// <inheritdoc cref="RunAsync{T}"/>
    public Task<T> RunNetworkAsync<T>(
        RepositoryContext repository,
        Func<WriteSession, CancellationToken, Task<T>> write,
        CancellationToken cancellationToken) =>
        RunCoreAsync(repository, write, cancellationToken, cancellationToken);

    /// <inheritdoc cref="RunNetworkAsync{T}"/>
    public Task RunNetworkAsync(RepositoryContext repository, Func<WriteSession, CancellationToken, Task> write, CancellationToken cancellationToken) =>
        RunNetworkAsync(repository, WithoutResult(write), cancellationToken);

    /// <summary>
    /// Waits for the running writes and lets no other start in their repositories. For the end of the application, once
    /// it takes no more requests.
    /// </summary>
    public Task CompleteAsync() => Task.WhenAll(_locks.Values.Select(gate => gate.WaitAsync()));

    private async Task<T> RunCoreAsync<T>(
        RepositoryContext repository,
        Func<WriteSession, CancellationToken, Task<T>> write,
        CancellationToken untilStarted,
        CancellationToken whileRunning)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(write);
        RemoteRepositoryReadOnlyException.ThrowIfRemote(repository);

        var gate = _locks.GetOrAdd(repository.CommonDirectory, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(untilStarted);
        try
        {
            var assessment = await trust.AssessAsync(repository.CommandDirectory, repository.GitDirectory, repository.CommonDirectory, untilStarted);
            if (!assessment.AllowsWrites)
            {
                throw new WritesNotAllowedException(assessment);
            }

            return await write(new WriteSession(repository, trust.BaseRunner), whileRunning);
        }
        finally
        {
            gate.Release();
        }
    }

    private static Func<WriteSession, CancellationToken, Task<bool>> WithoutResult(Func<WriteSession, CancellationToken, Task> write)
    {
        ArgumentNullException.ThrowIfNull(write);
        return async (session, token) =>
        {
            await write(session, token);
            return true;
        };
    }
}
