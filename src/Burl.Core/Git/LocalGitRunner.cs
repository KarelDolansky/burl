using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Burl.Core.Git;

/// <summary>
/// Runs the local git executable: no shell, arguments via <see cref="ProcessStartInfo.ArgumentList"/>, no optional locks,
/// stable C-locale output, no pager, no prompts (<see cref="GitCommandLine"/>).
/// </summary>
public sealed class LocalGitRunner(IOptions<GitOptions> options, ILogger<LocalGitRunner> logger) : GitProcessRunner(options.Value, logger)
{
    protected override ProcessStartInfo CreateStartInfo(GitRequest request)
    {
        var info = RedirectedStartInfo(Options.ExecutablePath, request.WorkingDirectory);
        foreach (var argument in GitCommandLine.Arguments(request, OperatingSystem.IsWindows()))
        {
            info.ArgumentList.Add(argument);
        }

        foreach (var variable in GitCommandLine.RemovedVariables)
        {
            info.Environment.Remove(variable);
        }

        foreach (var (name, value) in GitCommandLine.Variables)
        {
            info.Environment[name] = value;
        }

        return info;
    }

    protected override Exception Unavailable(GitRequest request, Win32Exception exception) =>
        new GitUnavailableException(
            $"Cannot start git ('{Options.ExecutablePath}') for {request}: {exception.Message}. Install git 2.30 or newer and make sure it is on PATH.",
            exception);
}
