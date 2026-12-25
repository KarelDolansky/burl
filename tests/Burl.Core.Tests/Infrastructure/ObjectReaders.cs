using Burl.Core.Git;
using Microsoft.Extensions.Options;

namespace Burl.Core.Tests.Infrastructure;

internal static class ObjectReaders
{
    public static GitObjectReader Create(IGitRunner runner, string repositoryPath, GitOptions? options = null, GitObjectCache? cache = null, TimeProvider? time = null)
    {
        var resolved = Options.Create(options ?? new GitOptions());
        return new GitObjectReader(runner, repositoryPath, cache ?? new GitObjectCache(resolved), resolved, resolved.Value.ObjectReaderIdleLimit, time ?? TimeProvider.System);
    }
}
