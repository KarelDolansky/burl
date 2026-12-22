using System.Collections.Frozen;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Burl.Core.Git;

/// <summary>
/// Runs the local git executable: no shell, arguments via <see cref="ProcessStartInfo.ArgumentList"/>, no optional locks,
/// stable C-locale output, no pager, no prompts, and only commands that pass <see cref="ReadOnlyCommandPolicy"/> or, for
/// requests marked as writes, <see cref="WriteCommandPolicy"/>.
/// </summary>
public sealed partial class LocalGitRunner(IOptions<GitOptions> options, ILogger<LocalGitRunner> logger) : IGitRunner
{
    /// <summary>
    /// Placed before every subcommand. <c>diff.autoRefreshIndex=false</c>: porcelain <c>git diff</c> rewrites the index
    /// after finding stat-only changes and ignores <c>--no-optional-locks</c> while doing so; its output is the same without it.
    /// <c>core.longpaths=true</c> (Windows): paths over 260 characters are read instead of failing.
    /// </summary>
    internal static readonly IReadOnlyList<string> GlobalArguments =
    [
        "--no-optional-locks",
        "-c", "core.quotepath=false",
        "-c", "color.ui=never",
        "-c", "core.pager=cat",
        "-c", "log.showSignature=false",
        "-c", "diff.autoRefreshIndex=false",
        .. (OperatingSystem.IsWindows() ? (string[])["-c", "core.longpaths=true"] : []),
    ];

    /// <summary>
    /// <c>--literal-pathspecs</c> for every subcommand that takes pathspecs: paths come from the UI and name files, so
    /// <c>*</c>, <c>?</c>, <c>[</c> and <c>:(magic)</c> are characters of the name. <c>check-ignore</c> takes plain
    /// path names, never pathspecs, and rejects the option. <c>stash</c> gets no paths from Burl and passes its own
    /// <c>:/</c> pathspec to the commands it runs, which literal pathspecs would turn into a file name (untracked files
    /// would be stashed but not removed).
    /// </summary>
    private const string LiteralPathspecs = "--literal-pathspecs";

    private static readonly FrozenSet<string> WithoutLiteralPathspecs = FrozenSet.Create(StringComparer.Ordinal, "check-ignore", "stash");

    /// <summary>Variables that would point git at another repository, index or object store than the one requested.</summary>
    private static readonly string[] RepositoryLocationVariables =
    [
        "GIT_DIR",
        "GIT_WORK_TREE",
        "GIT_INDEX_FILE",
        "GIT_OBJECT_DIRECTORY",
        "GIT_ALTERNATE_OBJECT_DIRECTORIES",
        "GIT_COMMON_DIR",
        "GIT_NAMESPACE",
        "GIT_EXTERNAL_DIFF",
    ];

    /// <summary>Pathspec modes that would change or conflict with <c>--literal-pathspecs</c>.</summary>
    private static readonly string[] PathspecVariables =
    [
        "GIT_GLOB_PATHSPECS",
        "GIT_NOGLOB_PATHSPECS",
        "GIT_ICASE_PATHSPECS",
    ];

    /// <summary>Editors that would override <c>core.editor</c> and start without a terminal; Burl never needs one.</summary>
    private static readonly string[] EditorVariables =
    [
        "GIT_EDITOR",
        "GIT_SEQUENCE_EDITOR",
    ];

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
                () => WriteStandardInputAsync(process, request.StandardInput, token),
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
        if (request.StandardInput is not null)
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

        var timeout = request.Timeout ?? options.Value.DefaultTimeout;
        using var timeoutSource = new CancellationTokenSource(timeout);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource.Token);

        using var process = new Process { StartInfo = CreateStartInfo(request) };
        var started = Stopwatch.GetTimestamp();
        Start(process, request);

        // Killing git closes its pipes, which ends every pending read and write.
        using var killOnStop = stop.Token.UnsafeRegister(static state => ProcessTree.Kill((Process)state!, entireTree: true), process);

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
            await process.WaitForExitAsync(stop.Token);

            // A stop can end the reads without an exception (a killed git closes its pipes, which reads as the end of
            // the output) and leave git already exited, with the exit code of a killed process.
            stop.Token.ThrowIfCancellationRequested();
        }
        catch (Exception) when (stop.IsCancellationRequested)
        {
            // Return only after git has exited: its working directory and files stay in use until then (Windows).
            await ProcessTree.KillAsync(process);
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
            await ProcessTree.KillAsync(process);
            throw;
        }

        var elapsed = Stopwatch.GetElapsedTime(started);
        var result = new GitResult(process.ExitCode, ReadOnlyMemory<byte>.Empty, stderr.Result);
        LogCompleted(logger, request, result.ExitCode, elapsed.TotalMilliseconds);

        if (!request.SuccessExitCodes.Contains(result.ExitCode))
        {
            throw new GitCommandFailedException(request.ToString(), result.ExitCode, result.StandardError);
        }

        return result;
    }

    private ProcessStartInfo CreateStartInfo(GitRequest request)
    {
        var info = new ProcessStartInfo(options.Value.ExecutablePath)
        {
            WorkingDirectory = request.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };

        foreach (var argument in GlobalArguments)
        {
            info.ArgumentList.Add(argument);
        }

        if (!WithoutLiteralPathspecs.Contains(request.Subcommand))
        {
            info.ArgumentList.Add(LiteralPathspecs);
        }

        foreach (var (key, value) in request.ConfigOverrides)
        {
            info.ArgumentList.Add("-c");
            info.ArgumentList.Add($"{key}={value}");
        }

        info.ArgumentList.Add(request.Subcommand);
        var arguments = request.Arguments.Skip(1);
        if (ReadOnlyCommandPolicy.HasAction(request.Subcommand))
        {
            info.ArgumentList.Add(request.Arguments[1]);
            arguments = arguments.Skip(1);
        }

        if (!request.Writes && ReadOnlyCommandPolicy.NeedsNoExternalDiff(request.Subcommand))
        {
            info.ArgumentList.Add("--no-ext-diff");
            info.ArgumentList.Add("--no-textconv");
        }
        else if (request.Subcommand == "blame")
        {
            info.ArgumentList.Add("--no-textconv");
        }

        if (ReadOnlyCommandPolicy.ScansWorkingTree(request.Subcommand))
        {
            info.ArgumentList.Add(ReadOnlyCommandPolicy.IgnoreDirtySubmodules);
        }

        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        foreach (var variable in RepositoryLocationVariables.Concat(PathspecVariables).Concat(EditorVariables))
        {
            info.Environment.Remove(variable);
        }

        info.Environment["GIT_OPTIONAL_LOCKS"] = "0";
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        info.Environment["GIT_PAGER"] = "cat";
        info.Environment["LC_ALL"] = "C";
        // Partial clones: a missing object is reported instead of fetched (git >= 2.44; older versions ignore it).
        info.Environment["GIT_NO_LAZY_FETCH"] = "1";

        return info;
    }

    private void Start(Process process, GitRequest request)
    {
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            throw new GitUnavailableException(
                $"Cannot start git ('{options.Value.ExecutablePath}') for {request}: {ex.Message}. Install git 2.30 or newer and make sure it is on PATH.",
                ex);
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

    private static async Task WriteStandardInputAsync(Process process, Stream? input, CancellationToken cancellationToken)
    {
        var stdin = process.StandardInput.BaseStream;
        try
        {
            if (input is not null)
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
