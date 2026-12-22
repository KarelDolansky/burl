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

    /// <exception cref="WritesNotAllowedException">The repository defines programs and is not trusted.</exception>
    /// <exception cref="RemoteRepositoryReadOnlyException">The repository was opened over SSH.</exception>
    public async Task<T> RunAsync<T>(
        RepositoryContext repository,
        Func<WriteSession, CancellationToken, Task<T>> write,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(write);
        RemoteRepositoryReadOnlyException.ThrowIfRemote(repository);

        var gate = _locks.GetOrAdd(repository.CommonDirectory, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var assessment = await trust.AssessAsync(repository.CommandDirectory, repository.GitDirectory, repository.CommonDirectory, cancellationToken);
            if (!assessment.AllowsWrites)
            {
                throw new WritesNotAllowedException(assessment);
            }

            return await write(new WriteSession(repository, trust.BaseRunner), cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc cref="RunAsync{T}"/>
    public Task RunAsync(RepositoryContext repository, Func<WriteSession, CancellationToken, Task> write, CancellationToken cancellationToken) =>
        RunAsync<bool>(
            repository,
            async (session, token) =>
            {
                await write(session, token);
                return true;
            },
            cancellationToken);
}
