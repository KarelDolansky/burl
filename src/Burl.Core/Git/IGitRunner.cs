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

    /// <summary>
    /// Runs a long-lived git process whose standard input and output belong to <paramref name="session"/>: it writes
    /// requests (and flushes them) and reads the answers. Input is closed when the session ends, which lets git exit.
    /// Errors as in <see cref="RunAsync"/>.
    /// </summary>
    /// <param name="request">The command; it must not set <see cref="GitRequest.StandardInput"/>.</param>
    /// <param name="session">Talks to git through its input and output streams.</param>
    /// <param name="cancellationToken">Stops git and the session.</param>
    Task<GitResult> RunInteractiveAsync(
        GitRequest request,
        Func<Stream, Stream, CancellationToken, Task> session,
        CancellationToken cancellationToken);
}
