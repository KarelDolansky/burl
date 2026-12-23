using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Burl.Core.Git;

/// <summary>
/// Runs one process per git request: checks the request against <see cref="ReadOnlyCommandPolicy"/> or, for requests
/// marked as writes, <see cref="WriteCommandPolicy"/>, feeds its input, reads its output and error streams, and stops the
/// process tree on cancellation or timeout (a read at once, a write with time to remove its lock files). Derived runners say which process runs git (<see cref="CreateStartInfo"/>).
/// </summary>
public abstract partial class GitProcessRunner(GitOptions options, ILogger logger) : IGitRunner
{
    /// <summary>How long a write may take to clean up after it was asked to end.</summary>
    private static readonly TimeSpan WriteStopGrace = TimeSpan.FromSeconds(5);

    protected GitOptions Options { get; } = options;

    /// <summary>The process that runs <paramref name="request"/>, with all three standard streams redirected.</summary>
    protected abstract ProcessStartInfo CreateStartInfo(GitRequest request);

    /// <summary>The error for a program that is not installed or could not be started.</summary>
    protected abstract Exception Unavailable(GitRequest request, string reason, Exception? inner);

    /// <summary>The error for an exit code the request does not accept.</summary>
    protected virtual Exception Failed(GitRequest request, GitResult result) =>
        new GitCommandFailedException(request.ToString(), result.ExitCode, result.StandardError);

    /// <summary>Start info with redirected streams and UTF-8 standard error.</summary>
    protected static ProcessStartInfo RedirectedStartInfo(string fileName, string workingDirectory) => new(fileName)
    {
        WorkingDirectory = workingDirectory,
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardInput = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        StandardErrorEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
    };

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
            (process, token) =>
            [
                () => WriteStandardInputAsync(process, request, token),
                () => readOutput(process.StandardOutput.BaseStream, token),
            ],
            cancellationToken);
    }

    public Task<GitResult> RunInteractiveAsync(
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

        return RunCoreAsync(request, (process, token) => [() => RunSessionAsync(process, session, token)], cancellationToken);
    }

    private async Task<GitResult> RunCoreAsync(
        GitRequest request,
        Func<Process, CancellationToken, IReadOnlyList<Func<Task>>> io,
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

        using var process = new Process { StartInfo = CreateStartInfo(request) };
        var started = Stopwatch.GetTimestamp();
        Start(process, request);

        // The end of git closes its pipes, which ends every pending read and write.
        var ending = new Lazy<Task>(() => request.Writes ? ProcessTree.StopAsync(process, WriteStopGrace) : ProcessTree.KillAsync(process));
        using var endOnStop = stop.Token.UnsafeRegister(static state => _ = ((Lazy<Task>)state!).Value, ending);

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

        var stderr = request.StandardErrorProgress is { } progress
            ? ReadProgressAsync(process.StandardError, progress, stop.Token)
            : process.StandardError.ReadToEndAsync(stop.Token);
        try
        {
            await Task.WhenAll([.. io(process, stop.Token).Select(Supervise), Supervise(() => stderr)]);
            await ProcessTree.WaitForExitAsync(process, stop.Token);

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
                throw new GitTimeoutException($"{request} did not finish within {timeout.TotalSeconds:0.#} s and was stopped.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
        catch
        {
            await ending.Value;
            throw;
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

    private void Start(Process process, GitRequest request)
    {
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            throw Unavailable(request, ex.Message, ex);
        }
    }

    private static async Task RunSessionAsync(Process process, Func<Stream, Stream, CancellationToken, Task> session, CancellationToken cancellationToken)
    {
        var stdin = process.StandardInput.BaseStream;
        try
        {
            await session(stdin, process.StandardOutput.BaseStream, cancellationToken);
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

    private static async Task<string> ReadProgressAsync(StreamReader reader, IProgress<string> progress, CancellationToken cancellationToken)
    {
        var kept = new StringBuilder();
        var line = new StringBuilder();
        var lastProgress = string.Empty;
        var previous = '\0';
        var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer, cancellationToken)) > 0)
        {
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
