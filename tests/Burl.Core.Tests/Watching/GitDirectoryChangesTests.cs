using Burl.Core.Watching;

namespace Burl.Core.Tests.Watching;

public sealed class GitDirectoryChangesTests
{
    [Theory]
    [InlineData("HEAD", RepositoryChanges.Head)]
    [InlineData("index", RepositoryChanges.Status)]
    [InlineData("info/exclude", RepositoryChanges.Status)]
    [InlineData("MERGE_HEAD", RepositoryChanges.Status)]
    [InlineData("CHERRY_PICK_HEAD", RepositoryChanges.Status)]
    [InlineData("REVERT_HEAD", RepositoryChanges.Status)]
    [InlineData("rebase-merge", RepositoryChanges.Status)]
    [InlineData("rebase-merge/done", RepositoryChanges.Status)]
    [InlineData("rebase-apply/applying", RepositoryChanges.Status)]
    [InlineData("sequencer/todo", RepositoryChanges.Status)]
    [InlineData("refs/heads/main", RepositoryChanges.Refs)]
    [InlineData("refs/remotes/origin/main", RepositoryChanges.Refs)]
    [InlineData("refs/tags/v1.0.0", RepositoryChanges.Refs)]
    [InlineData("packed-refs", RepositoryChanges.Refs)]
    [InlineData("reftable/tables.list", RepositoryChanges.Refs | RepositoryChanges.Head)]
    [InlineData("config", RepositoryChanges.Refs | RepositoryChanges.Status)]
    public void Classify_MapsGitFilesToTheViewsTheyChange(string path, RepositoryChanges expected) =>
        GitDirectoryChanges.Classify(path, sharedOnly: false).ShouldBe(expected);

    [Theory]
    [InlineData("index.lock")]
    [InlineData("HEAD.lock")]
    [InlineData("reftable/tables.list.lock")]
    [InlineData("refs/heads/main.lock")]
    [InlineData("objects/ab/cdef")]
    [InlineData("objects/pack/pack-1.pack")]
    [InlineData("logs/HEAD")]
    [InlineData("logs/refs/heads/main")]
    [InlineData("FETCH_HEAD")]
    [InlineData("ORIG_HEAD")]
    [InlineData("COMMIT_EDITMSG")]
    [InlineData("modules/sub/index")]
    [InlineData("worktrees/other/HEAD")]
    [InlineData("")]
    public void Classify_IgnoresFilesNoViewShows(string path) =>
        GitDirectoryChanges.Classify(path, sharedOnly: false).ShouldBe(RepositoryChanges.None);

    [Theory]
    [InlineData("HEAD", RepositoryChanges.None)]
    [InlineData("index", RepositoryChanges.None)]
    [InlineData("MERGE_HEAD", RepositoryChanges.None)]
    [InlineData("refs/heads/main", RepositoryChanges.Refs)]
    [InlineData("packed-refs", RepositoryChanges.Refs)]
    [InlineData("reftable/tables.list", RepositoryChanges.Refs)]
    [InlineData("config", RepositoryChanges.Refs | RepositoryChanges.Status)]
    public void Classify_SharedDirectoryOfALinkedWorktreeCountsOnlyRefsAndConfig(string path, RepositoryChanges expected) =>
        GitDirectoryChanges.Classify(path, sharedOnly: true).ShouldBe(expected);
}
