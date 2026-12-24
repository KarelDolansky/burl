using Burl.Core.Git;
using Burl.Core.Processes;
using Burl.Core.Ssh;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Burl.Core.Tests.Infrastructure;

/// <summary>The stand-in for the OpenSSH client (tests/Burl.FakeSsh), which runs the remote command with a local sh.</summary>
internal static class FakeSsh
{
    public static string Program => Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Burl.FakeSsh.exe" : "Burl.FakeSsh");

    public static SshOptions Options(bool share = false, string? socketDirectory = null, int ready = 0) =>
        new() { Program = Program, ShareConnections = share, SocketDirectory = socketDirectory, ReadyConnections = ready };

    public static SshGitRunners Runners(GitOptions? git = null)
    {
        var options = Microsoft.Extensions.Options.Options.Create(Options());
        var program = new SshProgram(options, new ExecutableLocator(new ProcessSystemEnvironment()));
        return new SshGitRunners(
            Microsoft.Extensions.Options.Options.Create(git ?? new GitOptions()),
            new SshConnections(program, options, TimeProvider.System, NullLogger<SshConnections>.Instance),
            NullLoggerFactory.Instance);
    }
}
