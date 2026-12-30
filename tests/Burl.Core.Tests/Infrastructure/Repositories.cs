using Burl.Core.Files;
using Burl.Core.Git;
using Burl.Core.Repositories;
using Burl.Core.Trust;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Burl.Core.Tests.Infrastructure;

internal static class Repositories
{
    public static RepositoryOpener CreateOpener(IRepositoryTrustStore? store = null, IGitRunner? runner = null, GitOptions? gitOptions = null)
    {
        runner ??= Runners.Create();
        var options = Options.Create(gitOptions ?? new GitOptions());
        return new RepositoryOpener(
            runner,
            new GitEnvironment(runner),
            new RepositoryTrust(runner, store ?? Substitute.For<IRepositoryTrustStore>()),
            new GitObjectCache(options),
            options,
            FakeSsh.Runners(),
            new PathProbe(TimeProvider.System),
            TimeProvider.System);
    }

    public static Task<RepositoryContext> OpenAsync(string path, IGitRunner? runner = null, GitOptions? gitOptions = null) =>
        CreateOpener(runner: runner, gitOptions: gitOptions).OpenAsync(path, TestContext.Current.CancellationToken);
}
