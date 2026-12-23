using System.Text;
using Burl.Core.Git;
using Burl.Core.Models;
using Burl.Core.Parsing;
using Burl.Core.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Core.Tests.Parsing;

public sealed class StatusParserTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();

    public void Dispose() => _repository.Dispose();

    [Fact]
    public async Task Parse_UnbornBranch()
    {
        var status = await StatusAsync();

        status.Branch.ShouldBe(new BranchStatus(null, "main", null, null, null));
        status.Branch.IsUnborn.ShouldBeTrue();
        status.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task Parse_CleanRepository()
    {
        _repository.WriteFile("a.txt", "a\n");
        var commit = _repository.Commit("Initial");

        var status = await StatusAsync();

        status.Branch.ShouldBe(new BranchStatus(commit, "main", null, null, null));
        status.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task Parse_IndexAndWorktreeChanges()
    {
        _repository.WriteFile("unstaged.txt", "1\n").WriteFile("staged.txt", "1\n").WriteFile("both.txt", "1\n")
            .WriteFile("deleted.txt", "1\n").WriteFile("staged-deletion.txt", "1\n");
        _repository.Commit("Initial");
        _repository.WriteFile("unstaged.txt", "2\n").WriteFile("staged.txt", "2\n").WriteFile("both.txt", "2\n")
            .WriteFile("added.txt", "new\n").DeleteFile("deleted.txt");
        _repository.Git("add", "staged.txt", "both.txt", "added.txt");
        _repository.Git("rm", "--quiet", "staged-deletion.txt");
        _repository.WriteFile("both.txt", "3\n");

        var entries = (await StatusAsync()).Entries.ToDictionary(e => e.Path);

        entries.Count.ShouldBe(6);
        ShouldHave(entries["unstaged.txt"], FileChange.Unmodified, FileChange.Modified);
        ShouldHave(entries["staged.txt"], FileChange.Modified, FileChange.Unmodified);
        ShouldHave(entries["both.txt"], FileChange.Modified, FileChange.Modified);
        ShouldHave(entries["added.txt"], FileChange.Added, FileChange.Unmodified);
        ShouldHave(entries["deleted.txt"], FileChange.Unmodified, FileChange.Deleted);
        ShouldHave(entries["staged-deletion.txt"], FileChange.Deleted, FileChange.Unmodified);

        var both = entries["both.txt"];
        both.Kind.ShouldBe(StatusEntryKind.Changed);
        both.HeadObject.ShouldBe(_repository.Git("rev-parse", "HEAD:both.txt"));
        both.IndexObject.ShouldBe(_repository.Git("rev-parse", ":both.txt"));
        both.HeadMode.ShouldBe("100644");
        both.IndexMode.ShouldBe("100644");
        both.WorktreeMode.ShouldBe("100644");
        entries["added.txt"].HeadMode.ShouldBe("000000");
        entries["staged-deletion.txt"].WorktreeMode.ShouldBe("000000");
    }

    [Fact]
    public async Task Parse_StagedRenameIntoPathWithSpaces()
    {
        _repository.WriteFile("old name.txt", "content that stays the same\n");
        _repository.Commit("Initial");
        Directory.CreateDirectory(_repository.FullPath("new dir"));
        _repository.Git("mv", "old name.txt", "new dir/new name.txt");

        var entry = (await StatusAsync()).Entries.ShouldHaveSingleItem();

        entry.Kind.ShouldBe(StatusEntryKind.RenamedOrCopied);
        entry.Path.ShouldBe("new dir/new name.txt");
        entry.OriginalPath.ShouldBe("old name.txt");
        entry.Index.ShouldBe(FileChange.Renamed);
        entry.Worktree.ShouldBe(FileChange.Unmodified);
        entry.Similarity.ShouldBe(100);
    }

    [Fact]
    public async Task Parse_RenameFollowedByOtherRecords()
    {
        _repository.WriteFile("a.txt", "content that stays the same\n").WriteFile("b.txt", "b\n");
        _repository.Commit("Initial");
        _repository.Git("mv", "a.txt", "c.txt");
        _repository.WriteFile("b.txt", "changed\n").WriteFile("d.txt", "untracked\n");

        var entries = (await StatusAsync()).Entries;

        entries.Select(e => (e.Kind, e.Path, e.OriginalPath)).ShouldBe(
            [
                (StatusEntryKind.Changed, "b.txt", null),
                (StatusEntryKind.RenamedOrCopied, "c.txt", "a.txt"),
                (StatusEntryKind.Untracked, "d.txt", null),
            ],
            ignoreOrder: true);
    }

    [Fact]
    public async Task Parse_NonAsciiPaths()
    {
        const string tracked = "složka/žluťoučký kůň.txt";
        const string untracked = "日本語 ファイル.txt";
        _repository.WriteFile(tracked, "1\n");
        _repository.Commit("Initial");
        _repository.WriteFile(tracked, "2\n").WriteFile(untracked, "new\n");

        var entries = (await StatusAsync()).Entries;

        entries.Select(e => e.Path).ShouldBe([tracked, untracked], ignoreOrder: true);
    }

    [Fact]
    public async Task Parse_CollapsedUntrackedDirectory()
    {
        _repository.WriteFile("tracked.txt", "1\n");
        _repository.Commit("Initial");
        _repository.WriteFile("new dir/a.txt", "a\n").WriteFile("new dir/sub/b.txt", "b\n");

        var collapsed = (await StatusAsync("--untracked-files=normal")).Entries.ShouldHaveSingleItem();
        var expanded = (await StatusAsync("--untracked-files=all")).Entries;

        collapsed.Kind.ShouldBe(StatusEntryKind.Untracked);
        collapsed.Path.ShouldBe("new dir/");
        collapsed.IsDirectory.ShouldBeTrue();
        expanded.Select(e => e.Path).ShouldBe(["new dir/a.txt", "new dir/sub/b.txt"], ignoreOrder: true);
    }

    [Fact]
    public async Task Parse_IgnoredFiles()
    {
        _repository.WriteFile(".gitignore", "*.log\n");
        _repository.Commit("Initial");
        _repository.WriteFile("build.log", "x\n");

        var withoutIgnored = (await StatusAsync()).Entries;
        var withIgnored = (await StatusAsync("--ignored")).Entries;

        withoutIgnored.ShouldBeEmpty();
        withIgnored.ShouldHaveSingleItem().ShouldBe(new StatusEntry(StatusEntryKind.Ignored, "build.log"));
    }

    [Fact]
    public async Task Parse_TypeChange()
    {
        // A gitlink in the index and a regular file in the working tree: a type change on every file system
        // (an index-only symlink is not one where git checks symlinks out as plain files).
        _repository.WriteFile("other.txt", "x\n");
        var commit = _repository.Commit("Initial");
        _repository.Git("update-index", "--add", "--cacheinfo", $"160000,{commit},module");
        _repository.Git("commit", "--quiet", "--message", "Add gitlink");
        _repository.WriteFile("module", "now a regular file\n");

        var entry = (await StatusAsync()).Entries.ShouldHaveSingleItem();

        entry.Path.ShouldBe("module");
        ShouldHave(entry, FileChange.Unmodified, FileChange.TypeChanged);
        entry.IndexMode.ShouldBe("160000");
        entry.WorktreeMode.ShouldBe("100644");
    }

    [Fact]
    public async Task Parse_ContentConflicts()
    {
        _repository.WriteFile("both-modified.txt", "base\n").WriteFile("deleted-by-them.txt", "base\n")
            .WriteFile("deleted-by-us.txt", "base\n");
        _repository.Commit("Base");
        _repository.Git("switch", "--quiet", "-c", "theirs");
        _repository.WriteFile("both-modified.txt", "theirs\n").WriteFile("both-added.txt", "theirs\n")
            .WriteFile("deleted-by-us.txt", "theirs\n").DeleteFile("deleted-by-them.txt");
        _repository.Commit("Theirs");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("both-modified.txt", "ours\n").WriteFile("both-added.txt", "ours\n")
            .WriteFile("deleted-by-them.txt", "ours\n").DeleteFile("deleted-by-us.txt");
        _repository.Commit("Ours");

        _repository.TryGit("merge", "theirs").ExitCode.ShouldBe(1);
        var entries = (await StatusAsync()).Entries.ToDictionary(e => e.Path);

        entries["both-modified.txt"].Conflict.ShouldBe(ConflictKind.BothModified);
        entries["both-added.txt"].Conflict.ShouldBe(ConflictKind.BothAdded);
        entries["deleted-by-them.txt"].Conflict.ShouldBe(ConflictKind.DeletedByThem);
        entries["deleted-by-us.txt"].Conflict.ShouldBe(ConflictKind.DeletedByUs);
        entries.Values.ShouldAllBe(e => e.Kind == StatusEntryKind.Unmerged && e.Index == FileChange.Unmerged);

        var bothModified = entries["both-modified.txt"];
        bothModified.HeadObject.ShouldBe(_repository.Git("rev-parse", ":1:both-modified.txt"));
        bothModified.IndexObject.ShouldBe(_repository.Git("rev-parse", ":2:both-modified.txt"));
        bothModified.TheirsObject.ShouldBe(_repository.Git("rev-parse", ":3:both-modified.txt"));
        bothModified.TheirsMode.ShouldBe("100644");
    }

    [Fact]
    public async Task Parse_RenameRenameConflict()
    {
        _repository.WriteFile("original.txt", "content that is long enough to be detected as a rename\n");
        _repository.Commit("Base");
        _repository.Git("switch", "--quiet", "-c", "theirs");
        _repository.Git("mv", "original.txt", "theirs.txt");
        _repository.Commit("Rename on theirs");
        _repository.Git("switch", "--quiet", "main");
        _repository.Git("mv", "original.txt", "ours.txt");
        _repository.Commit("Rename on ours");

        _repository.TryGit("merge", "theirs").ExitCode.ShouldBe(1);
        var entries = (await StatusAsync()).Entries.ToDictionary(e => e.Path);

        entries["original.txt"].Conflict.ShouldBe(ConflictKind.BothDeleted);
        entries["ours.txt"].Conflict.ShouldBe(ConflictKind.AddedByUs);
        entries["theirs.txt"].Conflict.ShouldBe(ConflictKind.AddedByThem);
    }

    [Fact]
    public async Task Parse_DetachedHead()
    {
        _repository.WriteFile("a.txt", "a\n");
        var commit = _repository.Commit("Initial");
        _repository.Git("switch", "--quiet", "--detach", "HEAD");

        var branch = (await StatusAsync()).Branch;

        branch.ShouldBe(new BranchStatus(commit, null, null, null, null));
        branch.IsDetached.ShouldBeTrue();
    }

    [Fact]
    public async Task Parse_UpstreamAheadAndBehind()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Base");
        _repository.Git("branch", "upstream");
        _repository.Commit("Ahead 1");
        _repository.Commit("Ahead 2");
        _repository.Git("switch", "--quiet", "upstream");
        _repository.Commit("Behind 1");
        _repository.Git("switch", "--quiet", "main");
        _repository.Git("branch", "--quiet", "--set-upstream-to", "upstream");

        var branch = (await StatusAsync()).Branch;

        branch.Upstream.ShouldBe("upstream");
        branch.Ahead.ShouldBe(2);
        branch.Behind.ShouldBe(1);
        branch.IsUpstreamGone.ShouldBeFalse();
    }

    [Fact]
    public async Task Parse_UpstreamThatNoLongerExists()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Base");
        _repository.Git("branch", "upstream");
        _repository.Git("branch", "--quiet", "--set-upstream-to", "upstream");
        _repository.Git("branch", "--quiet", "--delete", "upstream");

        var branch = (await StatusAsync()).Branch;

        branch.Upstream.ShouldBe("upstream");
        branch.Ahead.ShouldBeNull();
        branch.IsUpstreamGone.ShouldBeTrue();
    }

    [Fact]
    public async Task Parse_SubmoduleStates()
    {
        using var library = TestRepository.Create();
        library.WriteFile("lib.txt", "1\n");
        library.Commit("Library");
        _repository.WriteFile("app.txt", "app\n");
        _repository.Commit("App");
        _repository.Git("-c", "protocol.file.allow=always", "submodule", "--quiet", "add", library.Path, "libs/library");
        _repository.Commit("Add submodule");
        var submodule = Path.Combine(_repository.Path, "libs", "library");
        GitCli.Expect(submodule, null, "commit", "--quiet", "--allow-empty", "--message", "New commit inside");
        File.WriteAllText(Path.Combine(submodule, "lib.txt"), "changed\n");
        File.WriteAllText(Path.Combine(submodule, "untracked.txt"), "new\n");

        var plainGit = StatusParser.Parse(Encoding.UTF8.GetBytes(
            _repository.Git("status", "--porcelain=v2", "-z", "--branch", "--untracked-files=all"))).Entries.ShouldHaveSingleItem();
        var burl = (await StatusAsync()).Entries.ShouldHaveSingleItem();

        plainGit.Path.ShouldBe("libs/library");
        plainGit.Submodule.ShouldBe(new SubmoduleState(CommitChanged: true, HasTrackedChanges: true, HasUntrackedFiles: true));
        plainGit.Worktree.ShouldBe(FileChange.Modified);
        plainGit.IndexMode.ShouldBe("160000");
        burl.Submodule.ShouldBe(new SubmoduleState(CommitChanged: true, HasTrackedChanges: false, HasUntrackedFiles: false));
        burl.Worktree.ShouldBe(FileChange.Modified);
    }

    [Fact]
    public async Task Parse_PlainFilesHaveNoSubmoduleState()
    {
        _repository.WriteFile("a.txt", "1\n");
        _repository.Commit("Initial");
        _repository.WriteFile("a.txt", "2\n");

        (await StatusAsync()).Entries.ShouldHaveSingleItem().Submodule.ShouldBeNull();
    }

    [Fact]
    public void Parse_RejectsOutputWithoutNulTerminators() =>
        Should.Throw<GitOutputException>(() => StatusParser.Parse("# branch.head main\n"u8));

    [Fact]
    public void Parse_RejectsUnknownRecords() =>
        Should.Throw<GitOutputException>(() => StatusParser.Parse("x something\0"u8)).Message.ShouldContain("x something");

    private static void ShouldHave(StatusEntry entry, FileChange index, FileChange worktree)
    {
        entry.Index.ShouldBe(index, entry.Path);
        entry.Worktree.ShouldBe(worktree, entry.Path);
    }

    private async Task<WorkingTreeStatus> StatusAsync(params string[] extraArguments)
    {
        var result = await Runners.Create().RunAsync(
            new GitRequest(_repository.Path, ["status", "--porcelain=v2", "-z", "--branch", "--untracked-files=all", .. extraArguments]),
            TestContext.Current.CancellationToken);
        return StatusParser.Parse(result.StandardOutput.Span);
    }
}
