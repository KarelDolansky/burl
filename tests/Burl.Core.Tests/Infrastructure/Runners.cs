using Burl.Core.Git;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Burl.Core.Tests.Infrastructure;

internal static class Runners
{
    public static LocalGitRunner Create(GitOptions? options = null) =>
        new(Options.Create(options ?? new GitOptions()), NullLogger<LocalGitRunner>.Instance);
}
