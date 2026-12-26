using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Burl.Core.Git;

/// <summary>
/// Runs one process per git request: checks the request against <see cref="ReadOnlyCommandPolicy"/> or, for requests
/// marked as writes, <see cref="WriteCommandPolicy"/>, feeds its input, reads its output and error streams, and stops the
/// process tree on cancellation or timeout (a read at once, a write with time to remove its lock files). Derived runners start the process that runs git (<see cref="Start"/>).
/// </summary>
public abstract partial class GitProcessRunner(GitOptions options, ILogger logger) : IGitRunner
{
    /// <summary>How long a write may take to clean up after it was asked to end.</summary>
    private static readonly TimeSpan WriteStopGrace = TimeSpan.FromSeconds(5);

    /// <summary>How often a running write is looked at within its time limit, but no longer apart than <see cref="LongestTimeBetweenLooks"/>.</summary>
    private const int LooksPerLimit = 10;
    private static readonly TimeSpan LongestTimeBetweenLooks = TimeSpan.FromMinutes(1);

    protected GitOptions Options { get; } = options;

    /// <summary>Starts the process that runs <paramref name="request"/>, with all three standard streams redirected.</summary>
    /// <exception cref="GitUnavailableException">The program is not installed or could not be started.</exception>
    protected abstract Process Start(GitRequest request);

    /// <summary>The error for an exit code the request does not accept.</summary>
    protected virtual Exception Failed(GitRequest request, GitResult result) =>
        new GitCommandFailedException(request.ToString(), result.ExitCode, result.StandardError);

    public async Task<GitResult> RunAsync(GitRequest request, CancellationToken cancellationToken)
    {
        using var output = new MemoryStream();
        var result = await RunStreamingAsync(request, (stdout, ct) => stdout.CopyToAsync(output, ct), cancellationToken);
        return result with { StandardOutput = output.GetBuffer().AsMemory(0, (int)output.Length) };
    }

    public Task<GitResult> RunStreamingAsync(
        GitRequest request,
        Func<Stream, CancellationToken, Task> readOutput,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(readOutput);

        return RunCoreAsync(
            request,
            (process, output, token) =>
            [
                () => WriteStandardInputAsync(process, request, token),
                () => readOutput(output, token),
            ],
            cancellationToken);
    }

    public virtual Task<GitResult> RunInteractiveAsync(
        GitRequest request,
        Func<Stream, Stream, CancellationToken, Task> session,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(session);
        if (request.StandardInput is not null || request.StandardInputPaths is not null)
        {
            throw new ArgumentException("An interactive session writes standard input itself.", nameof(request));
        }

        return RunCoreAsync(request, (process, output, token) => [() => RunSessionAsync(process, output, session, token)], cancellationToken);
    }

    private async Task<GitResult> RunCoreAsync(
        GitRequest request,
        Func<Process, Stream, CancellationToken, IReadOnlyList<Func<Task>>> io,
        CancellationToken cancellationToken)
    {
        if (request.Writes)
        {
            WriteCommandPolicy.Validate(request);
        }
        else
        {
            ReadOnlyCommandPolicy.Validate(request);
        }

        var timeout = request.Timeout ?? (request.Writes ? Options.HookTimeout : Options.DefaultTimeout);
        using var timeoutSource = new CancellationTokenSource(timeout);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource.Token);

        var started = Stopwatch.GetTimestamp();
        using var process = Start(request);
        await using var write = request.Writes ? new WriteProcesses(process) : null;

        // Process.Dispose leaves the streams that were used open until the next garbage collection.
        using var stdin = process.StandardInput.BaseStream;

        // The end of git closes its pipes, which ends every pending read and write.
        var ending = new Lazy<Task>(() => write?.StopAsync(WriteStopGrace) ?? ProcessTree.KillAsync(process));
        using var endOnStop = stop.Token.UnsafeRegister(static state => _ = ((Lazy<Task>)state!).Value, ending);

        // Only writes run hooks, which can leave a program behind that keeps the pipes open.
        var exited = request.Writes ? ProcessTree.WaitForExitAsync(process, stop.Token) : null;
        using var stdout = exited is null ? process.StandardOutput.BaseStream : new ProcessOutputStream(process.StandardOutput.BaseStream, exited);
        using var errors = exited is null
            ? process.StandardError
            : new StreamReader(new ProcessOutputStream(process.StandardError.BaseStream, exited), process.StandardError.CurrentEncoding);

        // The first I/O failure stops git, so the other pipes cannot block while nobody reads them.
        ExceptionDispatchInfo? failure = null;
        async Task Supervise(Func<Task> io)
        {
            try
            {
                await io();
            }
            catch (Exception ex) when (!stop.IsCancellationRequested)
            {
                Interlocked.CompareExchange(ref failure, ExceptionDispatchInfo.Capture(ex), null);
                await stop.CancelAsync();
                throw;
            }
        }

        using var ended = new CancellationTokenSource();
        var watching = write is null ? Task.CompletedTask : ExtendWhileWorkingAsync(write, timeoutSource, timeout, ended.Token);
        var stderr = request.StandardErrorProgress is { } progress
            ? ReadProgressAsync(errors, progress, onOutput: () => timeoutSource.CancelAfter(timeout), stop.Token)
            : errors.ReadToEndAsync(stop.Token);
        try
        {
            await Task.WhenAll([.. io(process, stdout, stop.Token).Select(Supervise), Supervise(() => stderr)]);
            await (exited ?? ProcessTree.WaitForExitAsync(process, stop.Token));

            // A stop can end the reads without an exception (a killed git closes its pipes, which reads as the end of
            // the output) and leave git already exited, with the exit code of a killed process.
            stop.Token.ThrowIfCancellationRequested();
        }
        catch (Exception) when (stop.IsCancellationRequested)
        {
            // Return only after git has exited: its working directory and files stay in use until then (Windows).
            await ending.Value;
            failure?.Throw();
            if (timeoutSource.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                LogTimedOut(logger, request, timeout.TotalSeconds);
                var problem = (request.StandardErrorProgress, request.Writes) switch
                {
                    (null, false) => "did not finish within",
                    (null, true) => "did nothing for",
                    _ => "reported no progress for",
                };
                throw new GitTimeoutException($"{request} {problem} {timeout.TotalSeconds:0.#} s and was stopped.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
        catch
        {
            await ending.Value;
            throw;
        }
        finally
        {
            await ended.CancelAsync();
            await watching;
        }

        var elapsed = Stopwatch.GetElapsedTime(started);
        var result = new GitResult(process.ExitCode, ReadOnlyMemory<byte>.Empty, stderr.Result);
        LogCompleted(logger, request, result.ExitCode, elapsed.TotalMilliseconds);

        if (!request.SuccessExitCodes.Contains(result.ExitCode))
        {
            throw Failed(request, result);
        }

        return result;
    }

    /// <summary>
    /// Starts the time limit anew while git or a program it runs works. A write that is stopped leaves the files that it
    /// has written so far, and one that takes that long would never come to its end.
    /// </summary>
    private static async Task ExtendWhileWorkingAsync(WriteProcesses write, CancellationTokenSource limit, TimeSpan timeout, CancellationToken ended)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromTicks(Math.Min(timeout.Ticks / LooksPerLimit, LongestTimeBetweenLooks.Ticks)));
        try
        {
            while (await timer.WaitForNextTickAsync(ended))
            {
                if (await write.HaveWorkedAsync())
                {
                    limit.CancelAfter(timeout);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // git has ended.
        }
    }

    private static async Task RunSessionAsync(Process process, Stream output, Func<Stream, Stream, CancellationToken, Task> session, CancellationToken cancellationToken)
    {
        var stdin = process.StandardInput.BaseStream;
        try
        {
            await session(stdin, output, cancellationToken);
        }
        finally
        {
            try
            {
                // End of input lets git finish normally.
                await stdin.DisposeAsync();
            }
            catch (IOException)
            {
                // git has already closed its input.
            }
        }
    }

    private static async Task<string> ReadProgressAsync(StreamReader reader, IProgress<string> progress, Action onOutput, CancellationToken cancellationToken)
    {
        var kept = new StringBuilder();
        var line = new StringBuilder();
        var lastProgress = string.Empty;
        var previous = '\0';
        var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer, cancellationToken)) > 0)
        {
            onOutput();
            foreach (var character in buffer.AsSpan(0, read))
            {
                switch (character)
                {
                    case '\r':
                        lastProgress = line.ToString();
                        if (lastProgress.Length > 0)
                        {
                            progress.Report(lastProgress);
                        }

                        line.Clear();
                        break;
                    case '\n':
                        var text = line.Length == 0 && previous == '\r' ? lastProgress : line.ToString();
                        if (line.Length > 0)
                        {
                            progress.Report(text);
                        }

                        kept.Append(text).Append('\n');
                        line.Clear();
                        break;
                    default:
                        line.Append(character);
                        break;
                }

                previous = character;
            }
        }

        if (line.Length > 0)
        {
            progress.Report(line.ToString());
            kept.Append(line);
        }

        return kept.ToString();
    }

    private static async Task WriteStandardInputAsync(Process process, GitRequest request, CancellationToken cancellationToken)
    {
        var stdin = process.StandardInput.BaseStream;
        try
        {
            if (request.StandardInputPaths is { } paths)
            {
                await stdin.WriteAsync(Encoding.UTF8.GetBytes(string.Concat(paths.Select(path => path + '\0'))), cancellationToken);
            }
            else if (request.StandardInput is { } input)
            {
                await input.CopyToAsync(stdin, cancellationToken);
            }

            await stdin.DisposeAsync();
        }
        catch (IOException)
        {
            // git closed its input (it exited, for example on an error); the exit code and stderr report why.
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Request} exited with {ExitCode} in {ElapsedMs:0} ms")]
    private static partial void LogCompleted(ILogger logger, GitRequest request, int exitCode, double elapsedMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Request} timed out after {TimeoutSeconds} s")]
    private static partial void LogTimedOut(ILogger logger, GitRequest request, double timeoutSeconds);
}
