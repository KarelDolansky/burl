using Burl.Core.Git;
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
    public static RepositoryWriter CreateTrusting(GitOptions? options = null)
    {
        var store = Substitute.For<IRepositoryTrustStore>();
        store.IsTrustedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(true);
        return Create(store, options);
    }

    public static RepositoryWriter Create(IRepositoryTrustStore store, GitOptions? options = null)
    {
        options ??= new GitOptions { IndexLockWait = TimeSpan.FromMilliseconds(50) };
        return new RepositoryWriter(new RepositoryTrust(Runners.Create(options), store), Options.Create(options));
    }
}
