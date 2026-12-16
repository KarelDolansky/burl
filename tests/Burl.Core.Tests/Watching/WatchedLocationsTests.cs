using Burl.Core.Watching;

namespace Burl.Core.Tests.Watching;

public sealed class WatchedLocationsTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "burl-locations");
    private static readonly string WorkingTree = Path.Combine(Root, "repo");
    private static readonly string GitDirectory = Path.Combine(WorkingTree, ".git");

    private static string In(string directory, string relative) =>
        Path.Combine([directory, .. relative.Split('/')]);

    [Fact]
    public void Roots_OrdinaryRepositoryWatchesOnlyTheWorkingTree()
    {
        var locations = WatchedLocations.Of(WorkingTree, GitDirectory, GitDirectory);

        locations.Roots.ShouldBe([WorkingTree]);
    }

    [Fact]
    public void Roots_LinkedWorktreeAlsoWatchesTheSharedDirectoryOnce()
    {
        var worktree = Path.Combine(Root, "linked");
        var worktreeGitDirectory = In(GitDirectory, "worktrees/linked");

        var locations = WatchedLocations.Of(worktree, worktreeGitDirectory, GitDirectory);

        locations.Roots.ShouldBe([worktree, GitDirectory], ignoreOrder: true);
    }

    [Fact]
    public void Roots_BareRepositoryWatchesItsGitDirectory()
    {
        var bare = Path.Combine(Root, "bare.git");

        WatchedLocations.Of(null, bare, bare).Roots.ShouldBe([bare]);
    }

    [Fact]
    public void Classify_WorkingTreePathsAreRelativeWithForwardSlashes()
    {
        var locations = WatchedLocations.Of(WorkingTree, GitDirectory, GitDirectory);

        locations.Classify(In(WorkingTree, "src/app.ts")).ShouldBe((RepositoryChanges.None, "src/app.ts"));
        locations.Classify(WorkingTree).ShouldBe((RepositoryChanges.None, (string?)null));
        locations.Classify(In(Root, "repo-other/file")).ShouldBe((RepositoryChanges.None, (string?)null));
    }

    [Fact]
    public void Classify_PathsInTheGitDirectoryAreGitChanges()
    {
        var locations = WatchedLocations.Of(WorkingTree, GitDirectory, GitDirectory);

        locations.Classify(In(GitDirectory, "index")).ShouldBe((RepositoryChanges.Status, (string?)null));
        locations.Classify(In(GitDirectory, "refs/heads/main")).ShouldBe((RepositoryChanges.Refs, (string?)null));
        locations.Classify(In(GitDirectory, "objects/ab/cd")).ShouldBe((RepositoryChanges.None, (string?)null));
    }

    [Fact]
    public void Classify_LinkedWorktreeReadsItsOwnHeadAndTheSharedRefs()
    {
        var worktree = Path.Combine(Root, "linked");
        var worktreeGitDirectory = In(GitDirectory, "worktrees/linked");
        var locations = WatchedLocations.Of(worktree, worktreeGitDirectory, GitDirectory);

        locations.Classify(In(worktreeGitDirectory, "HEAD")).ShouldBe((RepositoryChanges.Head, (string?)null));
        locations.Classify(In(GitDirectory, "HEAD")).ShouldBe((RepositoryChanges.None, (string?)null));
        locations.Classify(In(GitDirectory, "index")).ShouldBe((RepositoryChanges.None, (string?)null));
        locations.Classify(In(GitDirectory, "refs/heads/main")).ShouldBe((RepositoryChanges.Refs, (string?)null));
        locations.Classify(In(GitDirectory, "worktrees/other/HEAD")).ShouldBe((RepositoryChanges.None, (string?)null));
    }
}
