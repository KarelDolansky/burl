using System.ComponentModel;
using System.Diagnostics;
using Burl.Core.Processes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Burl.Core.Git;

/// <summary>
/// Runs the local git executable, found by its absolute path (<see cref="ExecutableLocator"/>): no shell, arguments via <see cref="ProcessStartInfo.ArgumentList"/>, no optional locks,
/// stable C-locale output, no pager, no prompts (<see cref="GitCommandLine"/>).
/// </summary>
public sealed class LocalGitRunner(IOptions<GitOptions> options, ExecutableLocator locator, ILogger<LocalGitRunner> logger)
    : GitProcessRunner(options.Value, logger)
{
    protected override ProcessStartInfo CreateStartInfo(GitRequest request)
    {
        var program = locator.Locate(Options.ExecutablePath) ?? throw Unavailable(request, "it is not on PATH", null);
        var info = RedirectedStartInfo(program, request.WorkingDirectory);
        foreach (var argument in GitCommandLine.Arguments(request, OperatingSystem.IsWindows()))
        {
            info.ArgumentList.Add(argument);
        }

        foreach (var variable in GitCommandLine.RemovedVariables)
        {
            info.Environment.Remove(variable);
        }

        var variables = request.Unattended ? GitCommandLine.Variables.Concat(GitCommandLine.UnattendedVariables) : GitCommandLine.Variables;
        foreach (var (name, value) in variables)
        {
            info.Environment[name] = value;
        }

        return info;
    }

    protected override Exception Unavailable(GitRequest request, string reason, Exception? inner) =>
        new GitUnavailableException(
            $"Cannot start git ('{Options.ExecutablePath}') for {request}: {reason}. Install git 2.30 or newer and make sure it is on PATH.",
            inner);
}
