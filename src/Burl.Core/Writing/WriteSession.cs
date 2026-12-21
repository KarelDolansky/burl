using Burl.Core.Git;
using Burl.Core.Repositories;

namespace Burl.Core.Writing;

/// <summary>
/// One write operation in progress: runs write commands in the repository with the runner that applies no read
/// overrides, and reports git's lock files as <see cref="RepositoryLockedException"/>.
/// </summary>
public sealed class WriteSession(RepositoryContext repository, IGitRunner runner)
{
    public RepositoryContext Repository => repository;

    /// <exception cref="RepositoryLockedException">Another git process holds a lock of the repository.</exception>
    public async Task<GitResult> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var request = new GitRequest(repository.CommandDirectory, arguments) { Writes = true };
        try
        {
            return await runner.RunAsync(request, cancellationToken);
        }
        catch (GitCommandFailedException failed) when (RepositoryLockedException.IsLockFailure(failed.StandardError))
        {
            throw new RepositoryLockedException(failed.StandardError.Trim(), failed);
        }
    }
}
