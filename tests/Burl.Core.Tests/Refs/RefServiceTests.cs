using Burl.Core.Refs;
using Burl.Testing;

namespace Burl.Core.Tests.Refs;

public sealed class RefServiceTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("burl-refs-");

    public void Dispose()
    {
        _repository.Dispose();
        TestDirectory.Delete(_directory.FullName);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task UnbornRepositoryHasNoRefs()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await RefService.ListAsync(context, Token)).ShouldBeEmpty();
    }

    [Fact]
    public async Task ListsBranchesThenRemoteBranchesThenTags()
    {
        _repository.WriteFile("a.txt", "one\n");
        var first = _repository.Commit("One");
        _repository.WriteFile("a.txt", "two\n");
        var second = _repository.Commit("Two");
        _repository.Git("branch", "feature/login", first);
        _repository.Git("tag", "v1.0", first);
        _repository.Git("tag", "--annotate", "--message", "Release 2", "v2.0", second);
        var clonePath = Path.Combine(_directory.FullName, "clone");
        GitCli.Expect(_directory.FullName, null, "clone", "--quiet", new Uri(_repository.Path).AbsoluteUri, "clone");
        GitCli.Expect(clonePath, null, "switch", "--quiet", "--create", "topic", first);
        await using var context = await Infrastructure.Repositories.OpenAsync(clonePath);

        var refs = await RefService.ListAsync(context, Token);

        refs.ShouldBe(
        [
            new GitRef(RefKind.Branch, "main", "refs/heads/main", second, IsHead: false)
            {
                Upstream = new UpstreamTracking("origin/main", Gone: false, Ahead: 0, Behind: 0),
            },
            new GitRef(RefKind.Branch, "topic", "refs/heads/topic", first, IsHead: true),
            new GitRef(RefKind.RemoteBranch, "origin/feature/login", "refs/remotes/origin/feature/login", first, IsHead: false),
            new GitRef(RefKind.RemoteBranch, "origin/main", "refs/remotes/origin/main", second, IsHead: false),
            new GitRef(RefKind.Tag, "v1.0", "refs/tags/v1.0", first, IsHead: false),
            new GitRef(RefKind.Tag, "v2.0", "refs/tags/v2.0", second, IsHead: false),
        ]);
    }

    [Fact]
    public async Task LocalBranchesCarryTheirUpstreamState()
    {
        _repository.WriteFile("a.txt", "one\n");
        _repository.Commit("One");
        _repository.Git("branch", "feature");
        var clonePath = Path.Combine(_directory.FullName, "clone");
        GitCli.Expect(_directory.FullName, null, "clone", "--quiet", new Uri(_repository.Path).AbsoluteUri, "clone");
        GitCli.Expect(clonePath, null, "branch", "--quiet", "--track", "feature", "origin/feature");
        GitCli.Expect(clonePath, null, "branch", "--quiet", "lonely");
        GitCli.Expect(clonePath, null, "commit", "--quiet", "--allow-empty", "--message", "Local");
        _repository.WriteFile("a.txt", "two\n");
        _repository.Commit("Remote 1");
        _repository.WriteFile("a.txt", "three\n");
        _repository.Commit("Remote 2");
        _repository.Git("branch", "--delete", "--force", "feature");
        GitCli.Expect(clonePath, null, "fetch", "--quiet", "--prune");
        await using var context = await Infrastructure.Repositories.OpenAsync(clonePath);

        var branches = (await RefService.ListAsync(context, Token)).Where(r => r.Kind == RefKind.Branch).ToDictionary(r => r.Name, r => r.Upstream);

        branches["main"].ShouldBe(new UpstreamTracking("origin/main", Gone: false, Ahead: 1, Behind: 2));
        branches["feature"].ShouldBe(new UpstreamTracking("origin/feature", Gone: true, Ahead: 0, Behind: 0));
        branches["lonely"].ShouldBeNull();
    }

    [Fact]
    public async Task LeavesOutTagsOfTreesAndBlobs()
    {
        _repository.WriteFile("a.txt", "one\n");
        var commit = _repository.Commit("One");
        _repository.Git("tag", "tree-tag", "HEAD^{tree}");
        _repository.Git("tag", "--annotate", "--message", "A blob", "blob-tag", "HEAD:a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refs = await RefService.ListAsync(context, Token);

        refs.ShouldBe([new GitRef(RefKind.Branch, "main", "refs/heads/main", commit, IsHead: true)]);
    }

    [Fact]
    public async Task NamesWithNonAsciiCharactersAreKept()
    {
        _repository.WriteFile("a.txt", "one\n");
        var commit = _repository.Commit("One");
        _repository.Git("branch", "oprava-čísel");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refs = await RefService.ListAsync(context, Token);

        refs.ShouldContain(new GitRef(RefKind.Branch, "oprava-čísel", "refs/heads/oprava-čísel", commit, IsHead: false));
    }
}
