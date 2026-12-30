using Burl.Core.Remotes;

namespace Burl.Core.Tests.Remotes;

public sealed class RemoteUrlTests
{
    [Theory]
    [InlineData("https://alice:pears@example.com/repo.git", "https://example.com/repo.git")]
    [InlineData("https://token@example.com/repo.git", "https://example.com/repo.git")]
    [InlineData("https://alice:pe@rs@example.com/repo.git", "https://example.com/repo.git")]
    [InlineData("https://example.com/team/repo@v2", "https://example.com/team/repo@v2")]
    [InlineData("ftp://alice:pears@example.com/repo.git", "ftp://example.com/repo.git")]
    [InlineData("ssh://git@example.com:22/repo.git", "ssh://git@example.com:22/repo.git")]
    [InlineData("ssh://git:pears@example.com/repo.git", "ssh://git@example.com/repo.git")]
    [InlineData("svn://alice:pears@example.com/repo", "svn://alice@example.com/repo")]
    [InlineData("git@example.com:repo.git", "git@example.com:repo.git")]
    [InlineData("--message=https://alice:pears@example.com/", "--message=https://alice:pears@example.com/")]
    public void WithoutCredentials_KeepsWhatIsNoSecret(string url, string expected) => RemoteUrl.WithoutCredentials(url).ShouldBe(expected);
}
