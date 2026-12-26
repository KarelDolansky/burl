using Burl.Core.Parsing;
using Burl.Core.Repositories;
using Burl.Testing;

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

    [Theory]
    [InlineData(null, false, true)]
    [InlineData(null, true, false)]
    [InlineData("true", true, true)]
    [InlineData("always", false, true)]
    [InlineData("false", false, false)]
    [InlineData("0", false, false)]
    public async Task KeepsReflog_IsWhatGitDoes(string? setting, bool isBare, bool keeps)
    {
        using var repository = TestRepository.Create();
        if (setting is null)
        {
            repository.Git("config", "--unset", "core.logAllRefUpdates");
        }
        else
        {
            repository.Git("config", "core.logAllRefUpdates", setting);
        }

        repository.Git("config", "core.bare", isBare ? "true" : "false");
        var tree = repository.Git("write-tree");
        repository.Git("update-ref", "refs/heads/main", repository.Git("commit-tree", "-m", "First", tree));
        repository.TryGit("reflog", "exists", "refs/heads/main").ExitCode.ShouldBe(keeps ? 0 : 1);

        var config = await RepositoryConfig.ReadAsync(Infrastructure.Runners.Create(), repository.GitDirectory, TestContext.Current.CancellationToken);
        RepositoryConfig.KeepsReflog(config, isBare).ShouldBe(keeps);
    }
}
