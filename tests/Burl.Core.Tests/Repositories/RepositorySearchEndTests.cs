using Burl.Core.Git;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Stashes;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.Repositories;

/// <summary>A repository inside another one that git stops recognizing while Burl has it open.</summary>
public sealed class RepositorySearchEndTests : IDisposable
{
    private readonly TestRepository _outer = TestRepository.Create();
    private readonly RepositoryWriter _writer = Writers.CreateTrusting();
    private readonly string _inner;

    public RepositorySearchEndTests()
    {
        _outer.Git("config", "user.name", "Alice Example");
        _outer.Git("config", "user.email", "alice@example.com");
        _outer.WriteFile("outer.txt", "one\n").WriteFile("inner/a.txt", "one\n").Commit("Outer");
        _outer.WriteFile("outer.txt", "work\n").WriteFile("inner/a.txt", "work\n").WriteFile("inner/new.txt", "new\n");
        _inner = _outer.FullPath("inner");
        InInner("init", "--quiet", "--initial-branch=main");
        InInner("config", "user.name", "Alice Example");
        InInner("config", "user.email", "alice@example.com");
        InInner("add", "a.txt");
        InInner("commit", "--quiet", "--message=Inner");
    }

    public static TheoryData<string> NeededByGit => ["HEAD", "objects", "refs"];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _outer.Dispose();

    private string InInner(params string[] arguments) => GitCli.Expect(_inner, null, arguments);

    private string OuterState() =>
        _outer.Git("status", "--porcelain", "--untracked-files=all") + _outer.Git("stash", "list") + _outer.Git("log", "--all", "--format=%H")
        + File.ReadAllText(_outer.FullPath("outer.txt")) + File.ReadAllText(_outer.FullPath("inner/a.txt")) + File.ReadAllText(_outer.FullPath("inner/new.txt"));

    [Theory]
    [MemberData(nameof(NeededByGit))]
    public async Task WritesAndReads_NeverReachTheRepositoryAround(string needed)
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_inner);
        Directory.Move(Path.Combine(_inner, ".git", needed), Path.Combine(_inner, ".git", "moved"));
        InInner("rev-parse", "--show-prefix").Trim().ShouldBe("inner/");
        var before = OuterState();

        await Should.ThrowAsync<Exception>(() => StagingService.StageAsync(_writer, context, ["a.txt", "new.txt"], Token));
        await Should.ThrowAsync<Exception>(() => StashWriteService.PushAsync(_writer, context, "Mine", includeUntracked: true, evenIfFiltered: false, Token));
        var failure = await Should.ThrowAsync<GitCommandFailedException>(() => StatusService.GetStatusAsync(context, Token));

        failure.StandardError.ShouldContain("not a git repository");
        OuterState().ShouldBe(before);
    }

    [Fact]
    public async Task OpenAsync_FindsAWorkingTreeBelowTheFolderOfTheGitDirectory()
    {
        InInner("config", "core.worktree", "../source");
        Directory.CreateDirectory(Path.Combine(_inner, "source"));
        File.WriteAllText(Path.Combine(_inner, "source", "a.txt"), "changed\n");

        await using var context = await Infrastructure.Repositories.OpenAsync(_inner);
        await StagingService.StageAsync(_writer, context, ["a.txt"], Token);

        context.CommandDirectory.ShouldBe(Path.Combine(_inner, "source"));
        (await StatusService.GetStatusAsync(context, Token)).Changes.Staged.ShouldBe(1);
    }

    [Fact]
    public void Of_IsTheFolderAboveTheOneWithTheGitDirectory()
    {
        var root = Path.GetFullPath("/");
        var projects = Path.Combine(root, "projects");
        var repository = Path.Combine(projects, "repository");

        RepositorySearchEnd.Of(repository, Path.Combine(repository, ".git")).ShouldBe(projects);
        RepositorySearchEnd.Of(Path.Combine(repository, "source"), Path.Combine(repository, ".git")).ShouldBe(projects);
        RepositorySearchEnd.Of(Path.Combine(repository, "linked"), Path.Combine(repository, ".git", "worktrees", "linked")).ShouldBe(repository);
        RepositorySearchEnd.Of(Path.Combine(projects, "repository-2"), Path.Combine(repository, ".git")).ShouldBe(projects);
        RepositorySearchEnd.Of(Path.Combine(projects, "bare.git"), Path.Combine(projects, "bare.git")).ShouldBe(projects);
        RepositorySearchEnd.Of(projects, Path.Combine(projects, ".git")).ShouldBe(root);
        RepositorySearchEnd.Of(root, Path.Combine(root, ".git")).ShouldBeNull();
        RepositorySearchEnd.Of(Path.Combine(projects, $"a{Path.PathSeparator}b", "c"), Path.Combine(projects, $"a{Path.PathSeparator}b", "c", ".git")).ShouldBeNull();
    }

    [Theory]
    [InlineData("/srv/repository", "/srv/repository/.git", "/srv")]
    [InlineData("/srv/repository/source", "/srv/repository/.git", "/srv")]
    [InlineData("/srv/linked", "/srv/repository/.git/worktrees/linked", "/srv")]
    [InlineData("/srv/bare.git", "/srv/bare.git", "/srv")]
    [InlineData("/srv", "/srv/.git", "/")]
    [InlineData("/", "/.git", null)]
    [InlineData("/a:b/c", "/a:b/c/.git", null)]
    public void OfRemote_UsesThePathsOfTheServer(string commandDirectory, string gitDirectory, string? expected) =>
        RepositorySearchEnd.OfRemote(commandDirectory, gitDirectory).ShouldBe(expected);
}
