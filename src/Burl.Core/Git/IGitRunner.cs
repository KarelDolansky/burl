namespace Burl.Core.Git;

public interface IGitRunner
{
    /// <summary>Runs git and buffers its output.</summary>
    /// <exception cref="GitCommandNotAllowedException">The command is not read-only.</exception>
    /// <exception cref="GitCommandFailedException">git exited with a code the request does not accept.</exception>
    /// <exception cref="GitTimeoutException">git did not finish in time.</exception>
    /// <exception cref="GitUnavailableException">git cannot be started.</exception>
    Task<GitResult> RunAsync(GitRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Runs git and hands its standard output to <paramref name="readOutput"/> while it is produced (large listings).
    /// Returns the result with empty <see cref="GitResult.StandardOutput"/>. Errors as in <see cref="RunAsync"/>.
    /// </summary>
    /// <param name="request">The command.</param>
    /// <param name="readOutput">Reads standard output to its end. To stop early, cancel or throw: git blocks while output is unread.</param>
    /// <param name="cancellationToken">Stops git and the reader.</param>
    Task<GitResult> RunStreamingAsync(
        GitRequest request,
        Func<Stream, CancellationToken, Task> readOutput,
        CancellationToken cancellationToken);
}
