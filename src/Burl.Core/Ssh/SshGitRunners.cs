using Burl.Core.Git;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Burl.Core.Ssh;

/// <summary>Creates the runner and file reader of a server; all of them share <see cref="SshConnections"/>.</summary>
public sealed class SshGitRunners(SshProgram program, IOptions<GitOptions> gitOptions, SshConnections connections, ILoggerFactory loggers)
{
    public SshGitRunner Create(SshDestination destination) =>
        new(destination, program, connections, gitOptions.Value, loggers.CreateLogger<SshGitRunner>());

    public SshRepositoryFiles CreateFiles(SshDestination destination) =>
        new(destination, program, connections, gitOptions.Value.DefaultTimeout);
}
