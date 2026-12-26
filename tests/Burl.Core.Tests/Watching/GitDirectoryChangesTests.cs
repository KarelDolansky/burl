using Burl.Core.Watching;

namespace Burl.Core.Tests.Watching;

public sealed class GitDirectoryChangesTests
{
    [Theory]
    [InlineData("HEAD", RepositoryChanges.Head)]
    [InlineData("index", RepositoryChanges.Status)]
    [InlineData("info/exclude", RepositoryChanges.Status)]
    [InlineData("info/attributes", RepositoryChanges.Status)]
    [InlineData("MERGE_HEAD", RepositoryChanges.Status)]
    [InlineData("MERGE_AUTOSTASH", RepositoryChanges.Status)]
    [InlineData("CHERRY_PICK_HEAD", RepositoryChanges.Status)]
    [InlineData("REVERT_HEAD", RepositoryChanges.Status)]
    [InlineData("BISECT_LOG", RepositoryChanges.Status)]
    [InlineData("rebase-merge", RepositoryChanges.Status)]
    [InlineData("rebase-merge/done", RepositoryChanges.Status)]
    [InlineData("rebase-apply/applying", RepositoryChanges.Status)]
    [InlineData("sequencer/todo", RepositoryChanges.Status)]
    [InlineData("modules/sub/HEAD", RepositoryChanges.Status)]
    [InlineData("modules/libs/sub/refs/heads/main", RepositoryChanges.Status)]
    [InlineData("modules/sub/packed-refs", RepositoryChanges.Status)]
    [InlineData("modules/sub/reftable/tables.list", RepositoryChanges.Status)]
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
    [InlineData("modules/sub/objects/ab/cdef")]
    [InlineData("modules/sub/refs/remotes/origin/main")]
    [InlineData("worktrees/other/index")]
    [InlineData("worktrees/other/logs/HEAD")]
    [InlineData("worktrees/other/HEAD.lock")]
    [InlineData("")]
    public void Classify_IgnoresFilesNoViewShows(string path) =>
        GitDirectoryChanges.Classify(path, sharedOnly: false).ShouldBe(RepositoryChanges.None);

    [Theory]
    [InlineData("index", RepositoryChanges.None)]
    [InlineData("MERGE_HEAD", RepositoryChanges.None)]
    [InlineData("refs/heads/main", RepositoryChanges.Refs)]
    [InlineData("packed-refs", RepositoryChanges.Refs)]
    [InlineData("reftable/tables.list", RepositoryChanges.Refs)]
    [InlineData("config", RepositoryChanges.Refs | RepositoryChanges.Status)]
    public void Classify_SharedDirectoryOfALinkedWorktreeCountsOnlyRefsAndConfig(string path, RepositoryChanges expected) =>
        GitDirectoryChanges.Classify(path, sharedOnly: true).ShouldBe(expected);

    [Theory]
    [InlineData("worktrees/other", false)]
    [InlineData("worktrees/other/HEAD", false)]
    [InlineData("worktrees/other/gitdir", false)]
    [InlineData("worktrees/other/locked", false)]
    [InlineData("worktrees/other/reftable/tables.list", false)]
    [InlineData("worktrees/other/HEAD", true)]
    [InlineData("HEAD", true)]
    [InlineData("locked", false)]
    public void Classify_WhatTheListOfWorktreesShowsCountsAsRefs(string path, bool sharedOnly) =>
        GitDirectoryChanges.Classify(path, sharedOnly).ShouldBe(RepositoryChanges.Refs);
}
