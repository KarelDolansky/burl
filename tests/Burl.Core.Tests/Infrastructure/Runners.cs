using Burl.Core.Git;
using Burl.Core.Processes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Burl.Core.Tests.Infrastructure;

internal static class Runners
{
    public static LocalGitRunner Create(GitOptions? options = null) =>
        new(Options.Create(options ?? new GitOptions()), new ExecutableLocator(new ProcessSystemEnvironment()), NullLogger<LocalGitRunner>.Instance);
}
