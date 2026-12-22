using Burl.Core.Git;
using Burl.Core.Processes;
using Microsoft.Extensions.Options;

namespace Burl.Core.Ssh;

/// <summary>The configured OpenSSH client, found by its absolute path like every program Burl starts.</summary>
public sealed class SshProgram(IOptions<SshOptions> options, ExecutableLocator locator)
{
    /// <exception cref="GitUnavailableException">The client is not on <c>PATH</c>.</exception>
    public string Locate() => locator.Locate(options.Value.Program) ?? throw Unavailable("it is not on PATH", null);

    /// <summary>The error for a client that is not installed or could not be started.</summary>
    public GitUnavailableException Unavailable(string reason, Exception? inner) =>
        new($"Cannot start ssh ('{options.Value.Program}'): {reason}. Install the OpenSSH client and make sure it is on PATH.", inner);
}
