using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Burl.Core.Git;
using Microsoft.Extensions.Logging;

namespace Burl.Core.Ssh;

/// <summary>
/// Runs git on a server through the system <c>ssh</c>: <c>ssh -T -o BatchMode=yes … -- [user@]host '&lt;command&gt;'</c>.
/// The command is one line for the remote POSIX login shell, with every argument quoted: it removes the same
/// variables as a local run, exports the same ones, changes to the request's directory and runs git with the arguments
/// of <see cref="GitCommandLine"/>. ssh uses the user's <c>~/.ssh/config</c>, keys and agent and never prompts.
/// </summary>
public sealed class SshGitRunner(SshDestination destination, SshOptions sshOptions, SshConnections connections, GitOptions gitOptions, ILogger logger)
    : GitProcessRunner(gitOptions, logger)
{
    private const string NoDirectoryMessage = "burl: the directory does not exist or cannot be entered";

    public SshDestination Destination { get; } = destination;

    /// <summary>The remote shell command of <paramref name="request"/>.</summary>
    public static string RemoteCommand(GitRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var command = new StringBuilder();
        command.Append("unset ").AppendJoin(' ', GitCommandLine.RemovedVariables).Append("; ");
        command.Append("export ").AppendJoin(' ', GitCommandLine.Variables.Select(v => $"{v.Key}={PosixShell.Quote(v.Value)}")).Append("; ");
        command.Append("if cd -- ").Append(PosixShell.QuotePath(request.WorkingDirectory)).Append(" 2>/dev/null; then exec git");
        foreach (var argument in GitCommandLine.Arguments(request, windows: false))
        {
            command.Append(' ').Append(PosixShell.Quote(argument));
        }

        return command.Append("; else echo ").Append(PosixShell.Quote(NoDirectoryMessage)).Append(" >&2; exit 2; fi").ToString();
    }

    protected override ProcessStartInfo CreateStartInfo(GitRequest request)
    {
        var info = RedirectedStartInfo(sshOptions.Program, Path.GetTempPath());
        string[] arguments =
        [
            "-T",
            "-o", "BatchMode=yes",
            "-o", string.Create(CultureInfo.InvariantCulture, $"ConnectTimeout={(int)sshOptions.ConnectTimeout.TotalSeconds}"),
            .. connections.CommandOptions(Destination),
            .. SshConnections.PortArguments(Destination),
            "--", Destination.Target,
            RemoteCommand(request),
        ];
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        return info;
    }

    protected override Exception Unavailable(GitRequest request, Win32Exception exception) =>
        new GitUnavailableException(
            $"Cannot start ssh ('{sshOptions.Program}') for {request}: {exception.Message}. Install the OpenSSH client and make sure it is on PATH.",
            exception);

    /// <summary>ssh's own failures end with 255; a shell that cannot find git ends with 127; a missing directory with 2 and Burl's message.</summary>
    protected override Exception Failed(GitRequest request, GitResult result) => result.ExitCode switch
    {
        255 => new SshConnectionException(Destination, SshConnectionException.Classify(result.StandardError), result.StandardError),
        2 when result.StandardError.Contains(NoDirectoryMessage, StringComparison.Ordinal) =>
            new Repositories.NotARepositoryException($"'{request.WorkingDirectory}' does not exist on {Destination.Host}, or cannot be entered."),
        127 => new GitUnavailableException($"git is not installed on {Destination.Host}, or not on the PATH of a non-interactive shell there.\n{result.StandardError.Trim()}"),
        _ => base.Failed(request, result),
    };
}
