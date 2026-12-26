using Burl.Core.Git;
using Burl.Core.Storage;
using Burl.Core.Trust;
using Burl.Core.Writing;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Burl.Core.Tests.Infrastructure;

/// <summary>Repository writers over the real git. They hardly wait for a held index lock unless the options say so.</summary>
internal static class Writers
{
    /// <summary>A writer for repositories that nobody trusted.</summary>
    public static RepositoryWriter Create() => Create(Substitute.For<IRepositoryTrustStore>());

    /// <summary>A writer for repositories that are all trusted.</summary>
    public static RepositoryWriter CreateTrusting(GitOptions? options = null, IFreeSpace? freeSpace = null, IGitRunner? runner = null)
    {
        var store = Substitute.For<IRepositoryTrustStore>();
        store.IsTrustedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(true);
        return Create(store, options, freeSpace, runner);
    }

    public static RepositoryWriter Create(IRepositoryTrustStore store, GitOptions? options = null, IFreeSpace? freeSpace = null, IGitRunner? runner = null)
    {
        options ??= new GitOptions { IndexLockWait = TimeSpan.FromMilliseconds(50), IndexQuietTime = TimeSpan.Zero };
        return new RepositoryWriter(new RepositoryTrust(runner ?? Runners.Create(options), store), freeSpace ?? new FreeSpace(), Options.Create(options));
    }
}
