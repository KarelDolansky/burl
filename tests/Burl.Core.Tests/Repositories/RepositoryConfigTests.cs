using Burl.Core.Parsing;
using Burl.Core.Repositories;

namespace Burl.Core.Tests.Repositories;

public sealed class RepositoryConfigTests
{
    private static readonly ConfigEntry OfTheUser = new("global", "file:/home/config", "lfs.storage", "/data/lfs");
    private static readonly ConfigEntry OfTheRepository = new("local", "file:.git/config", "lfs.storage", "store");

    [Fact]
    public void LfsStorage_IsInTheGitDirectoryUnlessSet()
    {
        RepositoryConfig.LfsStorage([], isTrusted: true).ShouldBe("lfs");
        RepositoryConfig.LfsStorage([OfTheUser with { Value = null }], isTrusted: true).ShouldBe("lfs");
    }

    [Fact]
    public void LfsStorage_TheUsersOwnSettingNeedsNoTrust()
    {
        RepositoryConfig.LfsStorage([OfTheUser], isTrusted: false).ShouldBe("/data/lfs");
        RepositoryConfig.LfsStorage([OfTheUser, OfTheRepository], isTrusted: false).ShouldBe("/data/lfs");
        RepositoryConfig.LfsStorage([OfTheUser, OfTheRepository], isTrusted: true).ShouldBe("store");
    }
}
