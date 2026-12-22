using Burl.Core.GitHub;
using Burl.Core.Remotes;
using Burl.Core.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Core.Tests.GitHub;

public sealed class GitHubRepositoryTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("https://github.com/example-org/app.git")]
    [InlineData("https://github.com/example-org/app")]
    [InlineData("https://github.com/example-org/app/")]
    [InlineData("http://www.github.com/example-org/app.git")]
    [InlineData("git@github.com:example-org/app.git")]
    [InlineData("github.com:example-org/app")]
    [InlineData("ssh://git@github.com/example-org/app.git")]
    [InlineData("ssh://git@ssh.github.com:443/example-org/app.git")]
    [InlineData("git://github.com/example-org/app.git")]
    public void TryParse_ReadsTheOwnerAndNameOfARemoteOnGitHub(string url)
    {
        GitHubRepository.TryParse(url, out var owner, out var name).ShouldBeTrue();

        owner.ShouldBe("example-org");
        name.ShouldBe("app");
    }

    [Theory]
    [InlineData("https://gitlab.example/example-org/app.git")]
    [InlineData("https://github.com.example/example-org/app.git")]
    [InlineData("https://github.com/example-org")]
    [InlineData("https://github.com/example-org/app/tree/main")]
    [InlineData("https://github.com/-bad/app")]
    [InlineData("https://github.com/example-org/..")]
    [InlineData("file:///srv/github.com/example-org/app")]
    [InlineData("/srv/repos/app.git")]
    [InlineData("server.test:/srv/app.git")]
    public void TryParse_RefusesOtherUrls(string url) =>
        GitHubRepository.TryParse(url, out _, out _).ShouldBeFalse();

    [Fact]
    public void TryParse_AcceptsTheUnderscoreOfAManagedUser()
    {
        GitHubRepository.TryParse("git@github.com:alice_example/app.git", out var owner, out _).ShouldBeTrue();

        owner.ShouldBe("alice_example");
    }

    [Fact]
    public async Task Of_PrefersOriginAndElseTheFirstRemoteOnGitHub()
    {
        using var repository = TestRepository.Create();
        repository.Git("remote", "add", "mirror", "https://gitlab.example/example-org/app.git");
        repository.Git("remote", "add", "fork", "git@github.com:alice-example/app.git");
        repository.Git("remote", "add", "upstream", "https://github.com/example-org/app.git");
        var runner = Runners.Create();

        var withoutOrigin = GitHubRepository.Of(await RemoteService.ListAsync(runner, repository.Path, Token));
        repository.Git("remote", "add", "origin", "https://github.com/example-org/app.git");
        var withOrigin = GitHubRepository.Of(await RemoteService.ListAsync(runner, repository.Path, Token));

        withoutOrigin.ShouldBe(new GitHubRepository("fork", "alice-example", "app"));
        withOrigin.ShouldBe(new GitHubRepository("origin", "example-org", "app"));
        withOrigin!.WebUrl.ShouldBe(new Uri("https://github.com/example-org/app"));
    }

    [Fact]
    public void Of_IsNullWithoutARemoteOnGitHub() =>
        GitHubRepository.Of([new RemoteInfo("origin", "https://gitlab.example/example-org/app.git")]).ShouldBeNull();
}
