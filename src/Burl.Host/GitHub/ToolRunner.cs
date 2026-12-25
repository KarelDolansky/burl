using System.ComponentModel;
using System.Diagnostics;
using Burl.Core.Processes;
using Burl.Host.Editor;

namespace Burl.Host.GitHub;

/// <summary>The outcome of a finished helper program.</summary>
public sealed record ToolResult(int ExitCode, string Output, string Error);

/// <summary>The helper program is not installed or could not be started.</summary>
public sealed class ToolUnavailableException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>Runs a helper program found on <c>PATH</c> (<c>gh</c>, <c>secret-tool</c>) and collects its output; replaced in tests.</summary>
public interface IToolRunner
{
    /// <summary>The program is on <c>PATH</c>.</summary>
    bool IsAvailable(string program);

    /// <param name="program">Name of the program, resolved by <see cref="ExecutableLocator.FindOnPath"/>.</param>
    /// <param name="arguments">Passed through <see cref="ProcessStartInfo.ArgumentList"/>, never a shell.</param>
    /// <param name="input">Written to standard input, which is then closed; secrets never go on the command line.</param>
    /// <param name="cancellationToken">Kills the program.</param>
    /// <exception cref="ToolUnavailableException">The program is not on <c>PATH</c> or did not start.</exception>
    /// <exception cref="TimeoutException">The program ran longer than <see cref="ToolRunner.Timeout"/>.</exception>
    Task<ToolResult> RunAsync(string program, IReadOnlyList<string> arguments, string? input, CancellationToken cancellationToken);
}

internal sealed class ToolRunner(ExecutableLocator locator) : IToolRunner
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public bool IsAvailable(string program) => locator.FindOnPath(program) is not null;

    public async Task<ToolResult> RunAsync(string program, IReadOnlyList<string> arguments, string? input, CancellationToken cancellationToken)
    {
        var path = locator.FindOnPath(program) ?? throw new ToolUnavailableException($"'{program}' is not installed or not on PATH.");
        var startInfo = new ProcessStartInfo(path)
        {
            WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment["GH_PROMPT_DISABLED"] = "1";
        startInfo.Environment["NO_COLOR"] = "1";
        startInfo.Environment["LC_ALL"] = "C";

        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
        }
        catch (Win32Exception e)
        {
            throw new ToolUnavailableException($"'{program}' could not be started.", e);
        }

        using var stdin = process.StandardInput.BaseStream;
        using var stdout = process.StandardOutput;
        using var stderr = process.StandardError;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            var output = stdout.ReadToEndAsync(timeout.Token);
            var error = stderr.ReadToEndAsync(timeout.Token);
            await WriteInputAsync(process, input, timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return new ToolResult(process.ExitCode, await output, await error);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException($"'{program}' did not finish within {Timeout.TotalSeconds:0} seconds.");
        }
    }

    /// <summary>A program that exits without reading its input closes the pipe; its exit code tells what happened.</summary>
    private static async Task WriteInputAsync(Process process, string? input, CancellationToken cancellationToken)
    {
        try
        {
            if (input is not null)
            {
                await process.StandardInput.WriteAsync(input.AsMemory(), cancellationToken);
            }

            process.StandardInput.Close();
        }
        catch (IOException)
        {
        }
    }
}
