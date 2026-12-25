using System.Globalization;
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

    /// <summary>Subject, author and committer date of a commit as git prints them.</summary>
    private RefTip Tip(string commit)
    {
        var fields = _repository.Git("show", "--no-patch", "--format=%s%x00%an%x00%ct", commit).Split('\0');
        return new RefTip(fields[0], fields[1], DateTimeOffset.FromUnixTimeSeconds(long.Parse(fields[2], CultureInfo.InvariantCulture)));
    }

    [Fact]
    public async Task UnbornRepositoryHasNoRefs()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await RefService.ListAsync(context, Token)).Refs.ShouldBeEmpty();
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

        var refs = (await RefService.ListAsync(context, Token)).Refs;

        refs.ShouldBe(
        [
            new GitRef(RefKind.Branch, "main", "refs/heads/main", second, IsHead: false)
            {
                Upstream = "origin/main",
                Tip = Tip(second),
            },
            new GitRef(RefKind.Branch, "topic", "refs/heads/topic", first, IsHead: true) { Tip = Tip(first) },
            new GitRef(RefKind.RemoteBranch, "origin/feature/login", "refs/remotes/origin/feature/login", first, IsHead: false) { Tip = Tip(first) },
            new GitRef(RefKind.RemoteBranch, "origin/main", "refs/remotes/origin/main", second, IsHead: false) { Tip = Tip(second) },
            new GitRef(RefKind.Tag, "v1.0", "refs/tags/v1.0", first, IsHead: false) { Tip = Tip(first) },
            new GitRef(RefKind.Tag, "v2.0", "refs/tags/v2.0", second, IsHead: false) { Tip = Tip(second) },
        ]);
    }

    [Fact]
    public async Task LeavesOutTagsOfTreesAndBlobs()
    {
        _repository.WriteFile("a.txt", "one\n");
        var commit = _repository.Commit("One");
        _repository.Git("tag", "tree-tag", "HEAD^{tree}");
        _repository.Git("tag", "--annotate", "--message", "A blob", "blob-tag", "HEAD:a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refs = (await RefService.ListAsync(context, Token)).Refs;

        refs.ShouldBe([new GitRef(RefKind.Branch, "main", "refs/heads/main", commit, IsHead: true) { Tip = Tip(commit) }]);
    }

    [Fact]
    public async Task NamesWithNonAsciiCharactersAreKept()
    {
        _repository.WriteFile("a.txt", "one\n");
        var commit = _repository.Commit("One");
        _repository.Git("branch", "oprava-čísel");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refs = (await RefService.ListAsync(context, Token)).Refs;

        refs.ShouldContain(new GitRef(RefKind.Branch, "oprava-čísel", "refs/heads/oprava-čísel", commit, IsHead: false) { Tip = Tip(commit) });
    }
}
