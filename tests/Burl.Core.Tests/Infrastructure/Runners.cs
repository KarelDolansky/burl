using Burl.Core.Git;
using Burl.Core.Processes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Burl.Core.Tests.Infrastructure;

internal static class Runners
{
    private static readonly ProcessSystemEnvironment SystemEnvironment = new();

    public static LocalGitRunner Create(GitOptions? options = null)
    {
        var configured = Options.Create(options ?? new GitOptions());
        return new LocalGitRunner(configured, new GitProgram(configured, SystemEnvironment, new ExecutableLocator(SystemEnvironment)), NullLogger<LocalGitRunner>.Instance);
    }
}
