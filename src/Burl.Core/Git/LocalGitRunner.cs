using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Burl.Core.Git;

/// <summary>
/// Runs the local git executable, found by its absolute path (<see cref="GitProgram"/>): no shell, arguments via <see cref="ProcessStartInfo.ArgumentList"/>, no optional locks,
/// stable C-locale output, no pager, no prompts (<see cref="GitCommandLine"/>).
/// </summary>
public sealed class LocalGitRunner(IOptions<GitOptions> options, GitProgram git, ILogger<LocalGitRunner> logger)
    : GitProcessRunner(options.Value, logger)
{
    protected override Process Start(GitRequest request)
    {
        try
        {
            return Process.Start(StartInfo(request)) ?? throw Unavailable(request, "no process was started", null);
        }
        catch (Win32Exception ex)
        {
            throw Unavailable(request, ex.Message, ex);
        }
    }

    private ProcessStartInfo StartInfo(GitRequest request)
    {
        var program = git.Locate() ?? throw Unavailable(request, "it is not on PATH", null);
        var info = new ProcessStartInfo(program.Path)
        {
            WorkingDirectory = request.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };
        foreach (var argument in GitCommandLine.Arguments(request, OperatingSystem.IsWindows()))
        {
            info.ArgumentList.Add(argument);
        }

        foreach (var variable in GitCommandLine.RemovedVariables)
        {
            info.Environment.Remove(variable);
        }

        if (program.IsBehindLauncher)
        {
            info.Environment.Remove(GitProgram.EnvironmentIsSetVariable);
        }

        var variables = request.Unattended ? GitCommandLine.Variables.Concat(GitCommandLine.UnattendedVariables) : GitCommandLine.Variables;
        foreach (var (name, value) in variables)
        {
            info.Environment[name] = value;
        }

        return info;
    }

    private GitUnavailableException Unavailable(GitRequest request, string reason, Exception? inner) =>
        new(
            $"Cannot start git ('{Options.ExecutablePath}') for {request}: {reason}. Install git 2.30 or newer and make sure it is on PATH.",
            inner);
}
