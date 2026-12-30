using Burl.Core.Git;
using Burl.Core.Repositories;
using Burl.Core.Stashes;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Trust;
using Burl.Core.Writing;
using Burl.Testing;
using NSubstitute;

namespace Burl.Core.Tests.Stashes;

public sealed class StashWriteServiceTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();

    public StashWriteServiceTests()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.WriteFile("b.txt", "b\n");
        _repository.Commit("First");
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
    }

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RepositoryWriter Writer => Writers.Create();

    private string StashId(int index) => _repository.Git("rev-parse", $"stash@{{{index}}}");

    [Fact]
    public async Task PushAsync_SavesStagedAndUnstagedChangesWithTheMessageAsWritten()
    {
        _repository.WriteFile("a.txt", "staged\n");
        _repository.Git("add", "a.txt");
        _repository.WriteFile("b.txt", "unstaged\n");
        _repository.WriteFile("new.txt", "untracked\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var created = await StashWriteService.PushAsync(Writer, context, "-wip: half done", includeUntracked: false, evenIfFiltered: false, Token);

        created.ShouldBeTrue();
        _repository.Git("stash", "list", "--format=%gs").ShouldBe("On main: -wip: half done");
        _repository.Git("status", "--porcelain").ShouldBe("?? new.txt");
    }

    [Fact]
    public async Task PushAsync_IncludesUntrackedFilesWhenAskedAndReportsNothingToStash()
    {
        _repository.WriteFile("new.txt", "untracked\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await StashWriteService.PushAsync(Writer, context, message: " ", includeUntracked: true, evenIfFiltered: false, Token)).ShouldBeTrue();

        _repository.Git("status", "--porcelain").ShouldBeEmpty();
        _repository.Git("stash", "list", "--format=%gs").ShouldStartWith("WIP on main:");
        (await StashWriteService.PushAsync(Writer, context, message: null, includeUntracked: true, evenIfFiltered: false, Token)).ShouldBeFalse();
        _repository.Git("stash", "list", "--format=%gs").Split('\n').Length.ShouldBe(1);
    }

    [Theory]
    [InlineData("dir/held.txt", false)]
    [InlineData("dir/held.txt", true)]
    [InlineData("dir/tracked.txt", false)]
    [InlineData("dir/tracked.txt", true)]
    public async Task PushAsync_ChangesNothingWhenAFileCannotBeRemoved(string held, bool chosen)
    {
        _repository.WriteFile("dir/tracked.txt", "tracked\n");
        _repository.Commit("Add a folder");
        _repository.WriteFile(held, "mine\n").WriteFile("a.txt", "mine too\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var before = _repository.Git("status", "--porcelain", "--untracked-files=all");

        using (HeldFile.Hold(_repository.FullPath(held)))
        {
            var failure = await Should.ThrowAsync<FilesHeldException>(() => chosen
                ? StashWriteService.PushPathsAsync(Writer, context, null, ["a.txt", "dir/"], evenIfFiltered: false, Token)
                : StashWriteService.PushAsync(Writer, context, null, includeUntracked: true, evenIfFiltered: false, Token));
            failure.Paths.ShouldBe([held]);
        }

        _repository.Git("stash", "list").ShouldBeEmpty();
        _repository.Git("status", "--porcelain", "--untracked-files=all").ShouldBe(before);
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("mine too\n");
    }

    [Fact]
    public async Task PushPathsAsync_LeavesAHeldFileOutOfTheWayThatIsNotChosen()
    {
        _repository.WriteFile("dir/held.txt", "mine\n").WriteFile("a.txt", "mine too\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        using (HeldFile.Hold(_repository.FullPath("dir/held.txt")))
        {
            (await StashWriteService.PushPathsAsync(Writer, context, null, ["a.txt"], evenIfFiltered: false, Token)).ShouldBeTrue();
        }

        _repository.Git("status", "--porcelain").ShouldBe("?? dir/");
    }

    [Fact]
    public async Task PushAsync_SaysThatTheStashWasMadeWhenTheWorkingTreeIsNotCleaned()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess, "Uses the permissions of a folder.");
        _repository.WriteFile("outer/inner/new.txt", "mine\n").WriteFile("a.txt", "mine too\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        StashIncompleteException failure;
        using (HeldFile.Hold(_repository.FullPath("outer/inner")))
        {
            failure = await Should.ThrowAsync<StashIncompleteException>(() => StashWriteService.PushAsync(Writer, context, null, includeUntracked: true, evenIfFiltered: false, Token));
        }

        failure.Output.ShouldContain("outer/inner");
        _repository.Git("stash", "show", "--name-only", "stash@{0}").ShouldBe("a.txt");
        _repository.Git("ls-tree", "-r", "--name-only", "stash@{0}^3").ShouldBe("outer/inner/new.txt");
    }

    [Fact]
    public async Task PushAsync_SaysThatTheStashWasMadeWhenAnotherProcessLocksTheIndexMeanwhile()
    {
        var hook = Path.Combine(_repository.GitDirectory, "hooks", "reference-transaction");
        Directory.CreateDirectory(Path.GetDirectoryName(hook)!);
        File.WriteAllText(hook, "#!/bin/sh\n[ \"$1\" = committed ] && grep -q refs/stash && : > \"$(git rev-parse --git-dir)/index.lock\"\nexit 0\n");
        TestProgram.MakeExecutable(hook);
        _repository.WriteFile("a.txt", "mine\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failure = await Should.ThrowAsync<StashIncompleteException>(() =>
            StashWriteService.PushAsync(Writers.CreateTrusting(), context, null, includeUntracked: true, evenIfFiltered: false, Token));

        failure.Message.ShouldContain("another git process");
        failure.Output.ShouldContain("index.lock");
        File.Delete(Path.Combine(_repository.GitDirectory, "index.lock"));
        _repository.Git("stash", "show", "--name-only", "stash@{0}").ShouldBe("a.txt");
    }

    [Fact]
    public async Task PushAsync_PassesOnWhyThereIsNoStash()
    {
        _repository.WriteFile("a.txt", "mine\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var lockFile = _repository.HasRefFiles ? "refs/stash.lock" : "reftable/tables.list.lock";
        await File.WriteAllTextAsync(Path.Combine(_repository.GitDirectory, lockFile), string.Empty, Token);

        var refused = await Should.ThrowAsync<Exception>(() => StashWriteService.PushAsync(Writer, context, null, includeUntracked: true, evenIfFiltered: false, Token));

        refused.ToString().ShouldContain("Cannot save the current status");
        _repository.Git("status", "--porcelain").ShouldBe(" M a.txt");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("-only these")]
    public async Task PushPathsAsync_SavesAndCleansOnlyThePathsAndTakesThemLiterally(string? message)
    {
        _repository.WriteFile("staged.txt", "staged\n");
        _repository.Git("add", "staged.txt");
        _repository.WriteFile("a.txt", "changed\n");
        _repository.WriteFile("b.txt", "changed\n");
        _repository.WriteFile("[ab].txt", "untracked\n");
        _repository.WriteFile("new/one.txt", "untracked\n");
        _repository.WriteFile("other.txt", "untracked\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var created = await StashWriteService.PushPathsAsync(Writer, context, message, ["[ab].txt", "new/", "a.txt"], evenIfFiltered: false, Token);

        created.ShouldBeTrue();
        _repository.Git("status", "--porcelain").ShouldBe(" M b.txt\nA  staged.txt\n?? other.txt");
        _repository.Git("stash", "pop", "--quiet", "--index");
        _repository.Git("status", "--porcelain").ShouldBe(" M a.txt\n M b.txt\nA  staged.txt\n?? [ab].txt\n?? new/\n?? other.txt");
    }

    [Fact]
    public async Task PushPathsAsync_SavesADeletionInTheWorkingTreeAndReportsNothingToStash()
    {
        File.Delete(_repository.FullPath("b.txt"));
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await StashWriteService.PushPathsAsync(Writer, context, null, ["a.txt"], evenIfFiltered: false, Token)).ShouldBeFalse();
        (await StashWriteService.PushPathsAsync(Writer, context, null, ["b.txt"], evenIfFiltered: false, Token)).ShouldBeTrue();

        _repository.Git("status", "--porcelain").ShouldBeEmpty();
        _repository.Git("stash", "pop", "--quiet");
        _repository.Git("status", "--porcelain").ShouldBe(" D b.txt");
        await Should.ThrowAsync<ArgumentException>(() => StashWriteService.PushPathsAsync(Writer, context, null, [], evenIfFiltered: false, Token));
    }

    [Theory]
    [InlineData("b.txt", "D  b.txt")]
    [InlineData("kept.txt", "D  kept.txt\n?? kept.txt")]
    [InlineData("dir/", "D  dir/file.txt\n?? dir/")]
    [InlineData("added.txt", "AD added.txt")]
    [InlineData("gone.txt", "")]
    public async Task PushPathsAsync_RefusesAPathGitWouldStashOnlyHalfway(string path, string change)
    {
        _repository.WriteFile("kept.txt", "kept\n");
        _repository.WriteFile("dir/file.txt", "file\n");
        _repository.Commit("Second");
        switch (path)
        {
            case "b.txt":
                _repository.Git("rm", "--quiet", "b.txt");
                break;
            case "kept.txt":
                _repository.Git("rm", "--quiet", "--cached", "kept.txt");
                break;
            case "dir/":
                _repository.Git("rm", "--quiet", "dir/file.txt");
                _repository.WriteFile("dir/new.txt", "new\n");
                break;
            case "added.txt":
                _repository.WriteFile("added.txt", "added\n");
                _repository.Git("add", "added.txt");
                File.Delete(_repository.FullPath("added.txt"));
                break;
        }

        _repository.WriteFile("a.txt", "changed\n");
        var before = _repository.Git("status", "--porcelain");
        before.ShouldContain(change);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<PathNotStashableException>(() => StashWriteService.PushPathsAsync(Writer, context, null, ["a.txt", path], evenIfFiltered: false, Token)))
            .Message.ShouldContain(path);

        _repository.Git("status", "--porcelain").ShouldBe(before);
        _repository.Git("stash", "list").ShouldBeEmpty();
    }

    [Theory]
    [InlineData("lib/", true)]
    [InlineData("lib/", false)]
    [InlineData("lib/tool", true)]
    [InlineData("lib/tool/", false)]
    [InlineData(null, true)]
    public async Task PushAsync_RefusesARepositoryInsideOfThisOne(string? path, bool hasCommit)
    {
        _repository.Git("init", "--quiet", "lib/tool");
        _repository.WriteFile("lib/tool/work.txt", "work\n");
        if (hasCommit)
        {
            _repository.Git("-C", "lib/tool", "-c", "user.name=Alice Example", "-c", "user.email=alice@example.com", "commit", "--quiet", "--allow-empty", "--message", "Inside");
        }

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        Task<bool> PushPathAsync(string path) => StashWriteService.PushPathsAsync(Writer, context, null, [path], evenIfFiltered: false, Token);

        var refused = await Should.ThrowAsync<PathNotStashableException>(() => path is not null
            ? PushPathAsync(path)
            : StashWriteService.PushAsync(Writer, context, null, includeUntracked: true, evenIfFiltered: false, Token));

        refused.Message.ShouldStartWith("Cannot stash lib/tool:");
        _repository.Git("stash", "list").ShouldBeEmpty();

        // The other changes in the folder are stashed without it.
        _repository.WriteFile("lib/new.txt", "new\n").WriteFile("a.txt", "changed\n");
        (await PushPathAsync("lib")).ShouldBeTrue();
        _repository.Git("status", "--porcelain", "--untracked-files=all").ShouldBe(" M a.txt\n?? lib/tool/");
        _repository.Git("show", "stash@{0}^3:lib/new.txt").ShouldBe("new");

        // The other changes are stashed without it.
        _repository.WriteFile("a.txt", "changed\n");
        (await StashWriteService.PushAsync(Writer, context, null, includeUntracked: true, evenIfFiltered: false, Token)).ShouldBeTrue();
        File.ReadAllText(_repository.FullPath("lib/tool/work.txt")).ShouldBe("work\n");
    }

    [Fact]
    public async Task ApplyAsync_RestoresTheIndexWhenAskedAndPopDropsTheStash()
    {
        _repository.WriteFile("a.txt", "staged\n");
        _repository.Git("add", "a.txt");
        _repository.WriteFile("b.txt", "unstaged\n");
        _repository.Git("stash", "push", "--quiet");
        _repository.WriteFile("b.txt", "second\n");
        _repository.Git("stash", "push", "--quiet", "--message", "Second");
        var first = StashId(1);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var applied = await StashWriteService.ApplyAsync(Writer, context, first, pop: false, restoreIndex: true, Token);

        applied.Conflicts.ShouldBeFalse();
        _repository.Git("status", "--porcelain").ShouldBe("M  a.txt\n M b.txt");
        _repository.Git("stash", "list", "--format=%H").Split('\n').ShouldContain(first);

        _repository.Git("reset", "--quiet", "--hard");
        await StashWriteService.ApplyAsync(Writer, context, first, pop: true, restoreIndex: false, Token);

        _repository.Git("status", "--porcelain").ShouldBe(" M a.txt\n M b.txt");
        _repository.Git("stash", "list", "--format=%gs").ShouldBe("On main: Second");
    }

    [Fact]
    public async Task ApplyAsync_LeavesConflictsToResolveAndKeepsAPoppedStash()
    {
        _repository.WriteFile("a.txt", "stashed\n");
        _repository.Git("stash", "push", "--quiet");
        _repository.WriteFile("a.txt", "committed\n");
        _repository.Commit("Changed a");
        var stash = StashId(0);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var result = await StashWriteService.ApplyAsync(Writer, context, stash, pop: true, restoreIndex: false, Token);

        result.Conflicts.ShouldBeTrue();
        _repository.Git("ls-files", "--unmerged").ShouldNotBeEmpty();
        StashId(0).ShouldBe(stash);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApplyAsync_IsRefusedWhileFilesAreInConflictAlready(bool restoreIndex)
    {
        _repository.WriteFile("b.txt", "stashed\n");
        _repository.Git("stash", "push", "--quiet");
        var stash = StashId(0);
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.WriteFile("a.txt", "topic\n");
        _repository.Commit("Topic");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("a.txt", "main\n");
        _repository.Commit("Main");
        GitCli.Run(_repository.Path, null, "merge", "topic").ExitCode.ShouldBe(1);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<GitRefusedException>(() =>
            StashWriteService.ApplyAsync(Writer, context, stash, pop: true, restoreIndex, Token));

        File.ReadAllText(_repository.FullPath("b.txt")).ShouldBe("b\n");
        StashId(0).ShouldBe(stash);
    }

    [Fact]
    public async Task ApplyAsync_DoesNotRestoreTheIndexBecauseOfASetting()
    {
        _repository.WriteFile("a.txt", "1\n2\n3\n4\n5\n").Commit("Lines");
        _repository.WriteFile("a.txt", "one\n2\n3\n4\n5\n");
        _repository.Git("add", "a.txt");
        _repository.Git("stash", "push", "--quiet");
        _repository.WriteFile("a.txt", "1\n2\n3\n4\nfive\n").Commit("Changed a");
        _repository.Git("config", "stash.index", "true");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex: false, Token)).Conflicts.ShouldBeFalse();

        _repository.Git("status", "--porcelain").ShouldBe(" M a.txt");
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("one\n2\n3\n4\nfive\n");
    }

    [Fact]
    public async Task ApplyAsync_ReportsAnIndexThatCannotBeRestoredAndChangesThatWouldBeOverwritten()
    {
        _repository.WriteFile("a.txt", "staged\n");
        _repository.Git("add", "a.txt");
        _repository.Git("stash", "push", "--quiet");
        _repository.WriteFile("a.txt", "committed\n");
        _repository.Commit("Changed a");
        var stash = StashId(0);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var index = await Should.ThrowAsync<StashIndexConflictException>(() =>
            StashWriteService.ApplyAsync(Writer, context, stash, pop: false, restoreIndex: true, Token));
        index.Output.ShouldContain("--index");

        _repository.WriteFile("a.txt", "local\n");
        await EnsureLocalChangesAreRefusedAsync(context, () => StashWriteService.ApplyAsync(Writer, context, stash, pop: false, restoreIndex: false, Token));
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("local\n");
    }

    /// <summary>Newer git refuses them itself.</summary>
    private static async Task EnsureLocalChangesAreRefusedAsync(RepositoryContext context, Func<Task> apply)
    {
        if (context.Capabilities.StashKeepsLocalChanges)
        {
            (await Should.ThrowAsync<GitRefusedException>(apply)).Output.ShouldContain("a.txt");
        }
        else
        {
            (await Should.ThrowAsync<LocalChangesInTheWayException>(apply)).Paths.ShouldBe(["a.txt"]);
        }
    }

    /// <summary>Older git says the same when only the staged part is in the way; applying without it does not help here.</summary>
    [Fact]
    public async Task ApplyAsync_WithTheIndex_ReportsAChangeThatWouldBeOverwritten()
    {
        _repository.WriteFile("a.txt", "staged\n").Git("add", "a.txt");
        _repository.Git("stash", "push", "--quiet");
        _repository.WriteFile("a.txt", "local\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await EnsureLocalChangesAreRefusedAsync(context, () => StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex: true, Token));

        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("local\n");
        _repository.Git("stash", "list").ShouldNotBeEmpty();
    }

    [Theory]
    [InlineData("new/one.txt", "new/one.txt")]
    [InlineData("new", "new")]
    [InlineData("new/one.txt/inside", "new/one.txt")]
    public async Task ApplyAsync_AppliesNothingWhenAnUntrackedFileOfTheStashIsInTheWay(string existing, string inTheWay)
    {
        _repository.WriteFile("a.txt", "stashed\n");
        _repository.WriteFile("new/one.txt", "one\n");
        _repository.WriteFile("new/two.txt", "two\n");
        _repository.Git("stash", "push", "--quiet", "--include-untracked");
        _repository.WriteFile(existing, "other\n");
        var stash = StashId(0);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<StashFilesInTheWayException>(() =>
            StashWriteService.ApplyAsync(Writer, context, stash, pop: true, restoreIndex: true, Token));

        refused.Paths.ShouldBe([inTheWay]);
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("a\n");
        File.ReadAllText(_repository.FullPath(existing)).ShouldBe("other\n");
        StashId(0).ShouldBe(stash);
    }

    [Theory]
    [InlineData(null, "changed\n", false, true)]
    [InlineData(null, "changed\n", true, true)]
    [InlineData("staged\n", "changed\n", false, true)]
    [InlineData("stashed\n", "changed\n", false, false)]
    [InlineData("stashed\n", null, true, false)]
    [InlineData(null, "", false, false)]
    public async Task ApplyAsync_BringsNoNewFilesWhenGitWouldRefuseTheStash(string? staged, string? changed, bool restoreIndex, bool isRefused)
    {
        _repository.WriteFile("a.txt", "stashed\n").WriteFile("new/file.txt", "new\n");
        _repository.Git("stash", "push", "--include-untracked");
        var stash = _repository.Git("rev-parse", "stash@{0}");
        if (staged is not null)
        {
            _repository.WriteFile("a.txt", staged).Git("add", "a.txt");
        }

        if (changed is "")
        {
            _repository.DeleteFile("a.txt");
        }
        else if (changed is not null)
        {
            _repository.WriteFile("a.txt", changed);
        }

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var apply = () => StashWriteService.ApplyAsync(Writer, context, stash, pop: true, restoreIndex, Token);

        if (isRefused)
        {
            var before = _repository.Git("status", "--porcelain");
            var refused = await Should.ThrowAsync<LocalChangesInTheWayException>(apply);
            refused.Paths.ShouldBe(["a.txt"]);
            refused.Message.ShouldContain("the stash changes 'a.txt'");
            _repository.Git("status", "--porcelain").ShouldBe(before);
            _repository.Git("restore", "--staged", "--worktree", "a.txt");
        }

        (await apply()).Conflicts.ShouldBeFalse();
        File.ReadAllText(_repository.FullPath("new/file.txt")).ShouldBe("new\n");
        _repository.Git("stash", "list").ShouldBeEmpty();
    }

    [Theory]
    [InlineData("rm a.txt", null, "new.txt", false)]
    [InlineData("rm a.txt", null, "dir/new.txt", false)]
    [InlineData("rm a.txt", "rm dir/one.txt", "new.txt", false)]
    [InlineData("mv dir moved", null, "new.txt", false)]
    [InlineData("mv dir moved", null, "dir/new.txt", true)]
    [InlineData("add dir/new.txt", "mv dir moved", "moved/new.txt", true)]
    [InlineData("add dir/new.txt", "mv dir moved", "other/new.txt", true, false)]
    [InlineData("rm a.txt", "mv a.txt new.txt", "new.txt", true, false)]
    [InlineData("add new/deep.txt", null, "new", true)]
    [InlineData("add new/deep.txt", "rm a.txt", "new", true)]
    public async Task ApplyAsync_AsksToCommitANewFileFirstOnlyWhenARenameCanConcernIt(string stashed, string? current, string file, bool isRefused, bool doesGitRefuse = true)
    {
        var text = string.Concat(Enumerable.Range(1, 9).Select(line => $"line {line}\n"));
        _repository.WriteFile("dir/one.txt", "one\n" + text).WriteFile("dir/two.txt", "two\n" + text).WriteFile("a.txt", "a\n" + text).Commit("Files");
        Change(stashed);
        _repository.WriteFile("untracked.txt", "untracked\n").Git("stash", "push", "--quiet", "--include-untracked");
        if (current is not null)
        {
            Change(current);
        }

        if (!File.Exists(_repository.FullPath(file)))
        {
            _repository.WriteFile(file, "new\n").Git("add", file);
        }

        _repository.WriteFile(file, "changed since\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var apply = () => StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: false, restoreIndex: false, Token);

        if (isRefused)
        {
            (await Should.ThrowAsync<LocalChangesInTheWayException>(apply)).Paths.ShouldBe([file]);
            if (InstalledGit.Version >= new GitVersion(2, 47, 0))
            {
                // Older git makes a conflict of it.
                _repository.TryGit("stash", "apply").StandardError.Contains("would be overwritten", StringComparison.Ordinal).ShouldBe(doesGitRefuse);
            }
        }
        else
        {
            (await apply()).Conflicts.ShouldBeFalse();
            File.ReadAllText(_repository.FullPath("untracked.txt")).ShouldBe("untracked\n");
        }

        File.ReadAllText(_repository.FullPath(file)).ShouldBe("changed since\n");

        void Change(string command)
        {
            if (command.StartsWith("add ", StringComparison.Ordinal))
            {
                _repository.WriteFile(command[4..], "stashed\n");
            }

            _repository.Git(command.Split(' '));
        }
    }

    [Fact]
    public async Task ApplyAsync_RestoresAFileInPlaceOfADirectoryTheStashDeletes()
    {
        Assert.SkipUnless(InstalledGit.Version >= new GitVersion(2, 34, 0), "Older git writes the untracked files first.");
        _repository.WriteFile("dir/inside.txt", "inside\n");
        _repository.Commit("Directory");
        Directory.Delete(_repository.FullPath("dir"), recursive: true);
        _repository.WriteFile("dir", "now a file\n");
        var before = _repository.Git("status", "--porcelain");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        await StashWriteService.PushAsync(Writer, context, message: null, includeUntracked: true, evenIfFiltered: false, Token);
        _repository.Git("status", "--porcelain").ShouldBeEmpty();

        await StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex: true, Token);

        _repository.Git("status", "--porcelain").ShouldBe(before);
        File.ReadAllText(_repository.FullPath("dir")).ShouldBe("now a file\n");
    }

    [Theory]
    [InlineData("changed\n", true, true)]
    [InlineData("changed\n", true, false)]
    [InlineData("changed\n", false, true)]
    [InlineData("changed\n", false, false)]
    [InlineData("a\n", true, true)]
    [InlineData("a\n", true, false)]
    public async Task ApplyAsync_BringsBackAFileThatWasTakenOutOfTheIndex(string content, bool pop, bool restoreIndex)
    {
        Assert.SkipUnless(InstalledGit.Version >= new GitVersion(2, 34, 0), "Older git writes the untracked files first.");
        _repository.WriteFile("b.txt", "stashed too\n").WriteFile("new.txt", "new\n").WriteFile("a.txt", content);
        _repository.Git("rm", "--quiet", "--cached", "--force", "a.txt");
        _repository.Git("stash", "push", "--quiet", "--include-untracked");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await StashWriteService.ApplyAsync(Writer, context, StashId(0), pop, restoreIndex, Token)).Conflicts.ShouldBeFalse();

        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe(content);
        File.ReadAllText(_repository.FullPath("b.txt")).ShouldBe("stashed too\n");
        File.ReadAllText(_repository.FullPath("new.txt")).ShouldBe("new\n");
        _repository.Git("ls-files", "a.txt").ShouldBe(restoreIndex ? "" : "a.txt");
        string.IsNullOrEmpty(_repository.Git("stash", "list")).ShouldBe(pop);
    }

    [Theory]
    [InlineData("local\n", true)]
    [InlineData("local\n", false)]
    [InlineData(null, false)]
    public async Task ApplyAsync_LeavesAFileAloneWhoseChangeIsStagedAlreadyBesideOneThatWasTakenOutOfTheIndex(string? local, bool restoreIndex)
    {
        Assert.SkipUnless(InstalledGit.Version >= new GitVersion(2, 34, 0), "Older git writes the untracked files first.");
        Assert.SkipWhen(restoreIndex && InstalledGit.Version < new GitVersion(2, 98, 0), "Older git restores the staged part only when nothing else is staged.");
        _repository.WriteFile("b.txt", "b\n").WriteFile("c.txt", "c\n").Commit("Second");
        _repository.WriteFile("b.txt", "stashed\n").WriteFile("c.txt", "stashed too\n").Git("rm", "--quiet", "--cached", "a.txt");
        _repository.Git("stash", "push", "--quiet", "--include-untracked");
        _repository.Git("checkout", "--quiet", "stash@{0}", "--", "b.txt");
        _repository.DeleteFile("b.txt");
        if (local is not null)
        {
            _repository.WriteFile("b.txt", local);
        }

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        Task<StashApplyResult> ApplyAsync() => StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex, Token);

        if (local is null)
        {
            (await Should.ThrowAsync<StashNotDroppedException>(ApplyAsync)).Message.ShouldContain("b.txt");
        }
        else
        {
            (await ApplyAsync()).Conflicts.ShouldBeFalse();
            File.ReadAllText(_repository.FullPath("b.txt")).ShouldBe(local);
        }

        _repository.Git("show", ":b.txt").ShouldBe("stashed");
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("a\n");
        File.ReadAllText(_repository.FullPath("c.txt")).ShouldBe("stashed too\n");
        string.IsNullOrEmpty(_repository.Git("stash", "list")).ShouldBe(local is not null);
    }

    [Theory]
    [InlineData("docs/new.txt", "docs")]
    [InlineData("docs", "docs/new.txt")]
    public async Task ApplyAsync_AppliesNothingOfAStashWhoseOwnFilesAreInPlaceOfEachOther(string staged, string untracked)
    {
        _repository.WriteFile("a.txt", "stashed\n").WriteFile(staged, "staged\n").Git("add", staged);
        _repository.DeleteFile(staged);
        if (Directory.Exists(_repository.FullPath(untracked)))
        {
            Directory.Delete(_repository.FullPath(untracked));
        }

        _repository.WriteFile(untracked, "untracked\n").Git("stash", "push", "--quiet", "--include-untracked");
        if (File.Exists(_repository.FullPath(untracked)))
        {
            // git leaves the folder that took the place of the staged file.
            _repository.DeleteFile(untracked);
        }

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        foreach (var restoreIndex in new[] { true, false })
        {
            var refused = await Should.ThrowAsync<StashFilesInTheWayException>(() =>
                StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex, Token));

            refused.Paths.ShouldBe([untracked]);
            refused.Message.ShouldContain($"git show {StashId(0)[..10]}^3:<path>");
        }

        _repository.Git("status", "--porcelain").ShouldBeEmpty();
        _repository.Git("stash", "list").ShouldNotBeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_AppliesNothingWhenAFileIsInPlaceOfTheFolderOfAnUntrackedOne()
    {
        Assert.SkipUnless(InstalledGit.Version >= new GitVersion(2, 35, 0), "Older git cannot make this stash.");
        _repository.Git("rm", "--quiet", "--cached", "a.txt");
        _repository.DeleteFile("a.txt").WriteFile("a.txt/new.txt", "untracked\n").WriteFile("b.txt", "stashed too\n");
        _repository.Git("stash", "push", "--quiet", "--include-untracked");
        _repository.Git("rm", "--quiet", "--cached", "a.txt");
        _repository.Git("commit", "--quiet", "--message", "Not tracked");
        var before = _repository.Git("status", "--porcelain");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<StashFilesInTheWayException>(() =>
            StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex: false, Token))).Paths.ShouldBe(["a.txt"]);

        _repository.Git("status", "--porcelain").ShouldBe(before);
        _repository.Git("stash", "list").ShouldNotBeEmpty();
    }

    [Theory]
    [InlineData("new/deep/x.txt", "new")]
    [InlineData("new", "new/deep/x.txt")]
    public async Task ApplyAsync_RestoresNoIndexWithAFileAndAFolderOfTheSameName(string stashed, string committed)
    {
        Assert.SkipUnless(InstalledGit.Version < new GitVersion(2, 98, 0), "This git merges what was staged.");
        _repository.WriteFile(stashed, "stashed\n").Git("add", "--all");
        _repository.Git("stash", "push", "--quiet");
        _repository.WriteFile(committed, "committed\n").Commit("In its place");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<StashIndexConflictException>(() =>
            StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex: true, Token))).Output.ShouldContain($"'{stashed}'");

        _repository.Git("status", "--porcelain").ShouldBeEmpty();
        _repository.Git("stash", "list").ShouldNotBeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_AppliesNothingWhenOlderGitWouldStopAtAnUntrackedFileInPlaceOfADeletedFolder()
    {
        Assert.SkipUnless(InstalledGit.Version < new GitVersion(2, 34, 0), "This git writes the untracked files last.");
        _repository.WriteFile("dir/inside.txt", "inside\n").Commit("Directory");
        _repository.DeleteFile("dir/inside.txt");
        Directory.Delete(_repository.FullPath("dir"));
        _repository.WriteFile("dir", "untracked\n").Git("stash", "push", "--quiet", "--include-untracked");
        Directory.Delete(_repository.FullPath("dir"), recursive: true);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<StashFilesInTheWayException>(() =>
            StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex: false, Token))).Paths.ShouldBe(["dir"]);

        _repository.Git("status", "--porcelain").ShouldBe(" D dir/inside.txt");
        _repository.Git("stash", "list").ShouldNotBeEmpty();
    }

    /// <summary>git refuses to delete the file then, but brings back the untracked files all the same.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ApplyAsync_AppliesNothingWhenAFolderIsInPlaceOfAFileThatTheStashDeletes(bool restoreIndex)
    {
        _repository.DeleteFile("a.txt").WriteFile("new.txt", "untracked\n").Git("stash", "push", "--quiet", "--include-untracked");
        _repository.DeleteFile("a.txt");
        Directory.CreateDirectory(_repository.FullPath("a.txt"));
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var apply = () => StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex, Token);

        (await Should.ThrowAsync<LocalChangesInTheWayException>(apply)).Paths.ShouldBe(["a.txt"]);

        File.Exists(_repository.FullPath("new.txt")).ShouldBeFalse();
        _repository.Git("stash", "list").ShouldNotBeEmpty();
        Directory.Delete(_repository.FullPath("a.txt"));
        (await apply()).Conflicts.ShouldBeFalse();
        File.ReadAllText(_repository.FullPath("new.txt")).ShouldBe("untracked\n");
    }

    /// <summary>git leaves the folder of a submodule alone, whatever its commit is.</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task ApplyAsync_BringsBackTheChangeOfASubmoduleThatIsAtAnotherCommit(bool removed, bool restoreIndex)
    {
        using var library = TestRepository.Create();
        library.WriteFile("lib.txt", "one\n").Commit("Library");
        _repository.Git("-c", "protocol.file.allow=always", "submodule", "add", "--quiet", library.Path, "lib");
        _repository.Commit("Add a library");
        void CommitInLibrary() => GitCli.Expect(_repository.FullPath("lib"), null, "commit", "--quiet", "--allow-empty", "--message", "Two");
        _repository.WriteFile("new.txt", "untracked\n");
        if (removed)
        {
            _repository.Git("rm", "--quiet", "lib");
            _repository.Git("stash", "push", "--quiet", "--include-untracked");
            _repository.Git("-c", "protocol.file.allow=always", "submodule", "--quiet", "update", "--init");
            CommitInLibrary();
        }
        else
        {
            CommitInLibrary();
            _repository.Git("add", "lib");
            _repository.Git("stash", "push", "--quiet", "--include-untracked");
        }

        _repository.Git("diff", "--name-only").ShouldBe("lib");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex, Token)).Conflicts.ShouldBeFalse();

        File.ReadAllText(_repository.FullPath("new.txt")).ShouldBe("untracked\n");
        File.Exists(_repository.FullPath("lib/lib.txt")).ShouldBeTrue();
        _repository.Git("stash", "list").ShouldBeEmpty();
        _repository.Git("diff", "--cached", "--name-only", "--diff-filter=MD", "--", "lib").ShouldBe(restoreIndex ? "lib" : "");
    }

    /// <summary>Older git writes the untracked files, and stops then at the deleted file because the index still has it.</summary>
    [Fact]
    public async Task ApplyAsync_AppliesNothingOrAllWhenAFolderComesInPlaceOfADeletedFile()
    {
        _repository.WriteFile("app/new", "new\n").WriteFile("app/untracked", "untracked\n").Git("add", "app/new");
        _repository.Git("stash", "push", "--quiet", "--include-untracked");
        _repository.WriteFile("app", "file\n").Commit("File");
        _repository.DeleteFile("app");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var apply = () => StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex: false, Token);

        if (context.Capabilities.MergeKeepsLocalChanges)
        {
            await apply();
            File.ReadAllText(_repository.FullPath("app/untracked")).ShouldBe("untracked\n");
            File.ReadAllText(_repository.FullPath("app/new")).ShouldBe("new\n");
        }
        else
        {
            (await Should.ThrowAsync<LocalChangesInTheWayException>(apply)).Paths.ShouldBe(["app"]);
            Directory.Exists(_repository.FullPath("app")).ShouldBeFalse();
            _repository.Git("stash", "list").ShouldNotBeEmpty();
        }
    }

    /// <summary>The folder app seems renamed to lib, where a file of the same name as the new one in app is.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ApplyAsync_KeepsAStashThatGitWasNotSureAbout(bool pop)
    {
        foreach (var file in (string[])["app/d", "lib/a", "lib/c"])
        {
            _repository.WriteFile(file, string.Concat(Enumerable.Range(1, 20).Select(line => $"{file} {line}\n")));
        }

        _repository.Commit("Folders");
        _repository.Git("mv", "app/d", "lib/d");
        _repository.WriteFile("untracked.txt", "untracked\n").Git("stash", "push", "--quiet", "--include-untracked");
        _repository.WriteFile("app/c", "other\n").Commit("Next to it");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var apply = () => StashWriteService.ApplyAsync(Writer, context, StashId(0), pop, restoreIndex: false, Token);

        if (pop)
        {
            (await Should.ThrowAsync<StashNotDroppedException>(apply)).Message.ShouldContain("not sure");
        }
        else
        {
            (await apply()).Conflicts.ShouldBeFalse();
        }

        File.Exists(_repository.FullPath("lib/d")).ShouldBeTrue();
        File.Exists(_repository.FullPath("app/d")).ShouldBeFalse();
        File.ReadAllText(_repository.FullPath("untracked.txt")).ShouldBe("untracked\n");
        _repository.Git("stash", "list").ShouldNotBeEmpty();
    }

    /// <summary>The merge of older git does not notice the changes when the folder of the file was renamed.</summary>
    [Fact]
    public async Task ApplyAsync_KeepsLocalChangesInAMovedFolder()
    {
        foreach (var file in (string[])["lib/a", "lib/b", "lib/c"])
        {
            _repository.WriteFile(file, string.Concat(Enumerable.Range(1, 9).Select(line => $"{file} {line}\n")));
        }

        _repository.Commit("Folder");
        Directory.CreateDirectory(_repository.FullPath("app/in"));
        _repository.Git("mv", "lib/b", "app/in/d");
        _repository.Git("stash", "push", "--quiet");
        Directory.CreateDirectory(_repository.FullPath("app"));
        Directory.CreateDirectory(_repository.FullPath("lib/in"));
        _repository.Git("mv", "lib/a", "app/a");
        _repository.Git("mv", "lib/c", "app/c");
        _repository.Git("mv", "lib/b", "lib/in/d");
        _repository.Commit("Moved");
        _repository.WriteFile("lib/in/d", "only copy\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var apply = () => StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex: false, Token);
        if (context.Capabilities.StashKeepsLocalChanges)
        {
            (await apply()).Conflicts.ShouldBeTrue();
        }
        else
        {
            (await Should.ThrowAsync<LocalChangesInTheWayException>(apply)).Paths.ShouldBe(["lib/in/d"]);
            _repository.Git("status", "--porcelain").ShouldBe(" M lib/in/d");
        }

        File.ReadAllText(_repository.FullPath("lib/in/d")).ShouldBe("only copy\n");
        _repository.Git("stash", "list").ShouldNotBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ApplyAsync_AppliesANewFileInPlaceOfAFolder(bool restoreIndex)
    {
        _repository.WriteFile("lib/one.txt", "one\n").Commit("Folder");
        _repository.Git("rm", "--quiet", "lib/one.txt");
        _repository.WriteFile("lib", "file\n").WriteFile("a.txt", "stashed\n").Git("add", "--all");
        _repository.Git("stash", "push", "--quiet");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex, Token)).Conflicts.ShouldBeFalse();

        File.ReadAllText(_repository.FullPath("lib")).ShouldBe("file\n");
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("stashed\n");
        _repository.Git("stash", "list").ShouldBeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_AppliesNothingWhenOlderGitWouldStopAtAChangedFileThatWasTakenOutOfTheIndex()
    {
        Assert.SkipUnless(InstalledGit.Version < new GitVersion(2, 34, 0), "This git writes the untracked files last.");
        _repository.WriteFile("a.txt", "changed\n").WriteFile("new.txt", "new\n").Git("rm", "--quiet", "--cached", "--force", "a.txt");
        _repository.Git("stash", "push", "--quiet", "--include-untracked");
        _repository.DeleteFile("a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<StashFilesInTheWayException>(() =>
            StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex: true, Token))).Paths.ShouldBe(["a.txt"]);

        _repository.Git("status", "--porcelain").ShouldBe(" D a.txt");
        _repository.Git("stash", "list").ShouldNotBeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_KeepsAStashWhoseFileHasOtherContentInTheCommitNow()
    {
        Assert.SkipUnless(InstalledGit.Version >= new GitVersion(2, 34, 0), "Older git writes the untracked files first.");
        _repository.Git("rm", "--quiet", "--cached", "a.txt");
        _repository.WriteFile("b.txt", "stashed too\n").Git("stash", "push", "--quiet", "--include-untracked");
        _repository.WriteFile("a.txt", "other\n").Commit("Other");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<StashFilesInTheWayException>(() =>
            StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex: false, Token))).Paths.ShouldBe(["a.txt"]);

        _repository.Git("stash", "list").ShouldNotBeEmpty();
        _repository.Git("status", "--porcelain").ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ApplyAsync_AppliesNothingWhenAFolderIsInPlaceOfAFileThatWasTakenOutOfTheIndex(bool pop)
    {
        _repository.Git("rm", "--quiet", "--cached", "a.txt");
        _repository.WriteFile("b.txt", "stashed too\n").Git("stash", "push", "--quiet", "--include-untracked");
        _repository.DeleteFile("a.txt");
        _repository.WriteFile("a.txt/inside.txt", "mine\n").Git("add", "--all");
        var before = _repository.Git("status", "--porcelain");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<StashFilesInTheWayException>(() =>
            StashWriteService.ApplyAsync(Writer, context, StashId(0), pop, restoreIndex: false, Token))).Paths.ShouldBe(["a.txt"]);

        _repository.Git("status", "--porcelain").ShouldBe(before);
        File.ReadAllText(_repository.FullPath("b.txt")).ShouldNotBe("stashed too\n");
        _repository.Git("stash", "list").ShouldNotBeEmpty();
    }

    [Theory]
    [InlineData("nothing else")]
    [InlineData("another file")]
    [InlineData("a file that is not tracked any more")]
    public async Task ApplyAsync_PutsAFileInPlaceOfAFolderThatTheStashEmpties(string folderHas)
    {
        _repository.WriteFile("dir/deep/inside.txt", "inside\n").Commit("Directory");
        Directory.Delete(_repository.FullPath("dir"), recursive: true);
        _repository.WriteFile("dir", "a file now\n").Git("stash", "push", "--quiet", "--include-untracked");
        if (folderHas == "another file")
        {
            _repository.WriteFile("dir/mine.txt", "mine\n");
        }
        else if (folderHas != "nothing else")
        {
            _repository.Git("rm", "--quiet", "--cached", "dir/deep/inside.txt");
        }

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        Task<StashApplyResult> ApplyAsync() => StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex: false, Token);

        if (folderHas != "nothing else" || InstalledGit.Version < new GitVersion(2, 34, 0))
        {
            (await Should.ThrowAsync<StashFilesInTheWayException>(ApplyAsync)).Paths.ShouldBe(["dir"]);
            File.ReadAllText(_repository.FullPath("dir/deep/inside.txt")).ShouldBe("inside\n");
            _repository.Git("stash", "list").ShouldNotBeEmpty();
        }
        else
        {
            (await ApplyAsync()).Conflicts.ShouldBeFalse();
            File.ReadAllText(_repository.FullPath("dir")).ShouldBe("a file now\n");
            _repository.Git("stash", "list").ShouldBeEmpty();
        }
    }

    [Theory]
    [InlineData("a.txt")]
    [InlineData("dir")]
    public async Task ApplyAsync_AppliesNothingWhenOlderGitWouldStopAtItsOwnFile(string file)
    {
        Assert.SkipWhen(InstalledGit.Version >= new GitVersion(2, 34, 0), "This git writes the untracked files last.");
        _repository.WriteFile("dir/inside.txt", "inside\n").Commit("Directory");
        _repository.Git("rm", "--quiet", "-r", "--cached", file);
        if (file == "dir")
        {
            Directory.Delete(_repository.FullPath(file), recursive: true);
        }

        _repository.WriteFile(file, "changed\n").WriteFile("new.txt", "new\n");
        _repository.Git("stash", "push", "--quiet", "--include-untracked");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<StashFilesInTheWayException>(() =>
            StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex: false, Token));

        _repository.Git("status", "--porcelain").ShouldBeEmpty();
        _repository.Git("stash", "list").ShouldNotBeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_SaysThatThereAreConflictsBesideAFileThatWasTakenOutOfTheIndex()
    {
        Assert.SkipUnless(InstalledGit.Version >= new GitVersion(2, 34, 0), "Older git writes the untracked files first.");
        _repository.WriteFile("b.txt", "b\n").Commit("Second");
        _repository.Git("rm", "--quiet", "--cached", "a.txt");
        _repository.WriteFile("b.txt", "stashed\n").Git("stash", "push", "--quiet", "--include-untracked");
        _repository.WriteFile("b.txt", "other\n").Commit("Other");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex: true, Token)).Conflicts.ShouldBeTrue();

        _repository.Git("stash", "list").ShouldNotBeEmpty();
        _repository.Git("status", "--porcelain").ShouldContain("UU b.txt");
    }

    [Theory]
    [InlineData("docs", "docs/new.txt")]
    [InlineData("lib/a.txt", "lib")]
    public async Task ApplyAsync_AppliesNothingWhenSomethingElseIsInPlaceOfAFileWithAStagedPart(string file, string inPlace)
    {
        _repository.WriteFile("b.txt", "b\n").WriteFile(file, "tracked\n").Commit("Second");
        _repository.Git("rm", "--quiet", "--cached", file);
        _repository.WriteFile("b.txt", "stashed\n").Git("stash", "push", "--quiet");
        _repository.DeleteFile(file);
        if (Directory.Exists(_repository.FullPath(inPlace)))
        {
            Directory.Delete(_repository.FullPath(inPlace));
        }

        _repository.WriteFile(inPlace, "local\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<StashIndexConflictException>(() =>
            StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex: true, Token));

        refused.Output.ShouldContain(file);
        File.ReadAllText(_repository.FullPath("b.txt")).ShouldBe("b\n");
        File.ReadAllText(_repository.FullPath(inPlace)).ShouldBe("local\n");
        _repository.Git("diff", "--cached", "--name-only").ShouldBeEmpty();
        _repository.Git("stash", "list").ShouldNotBeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_AppliesNothingWhenTheStagedPartOfAChangedFileCannotComeBack()
    {
        _repository.WriteFile("b.txt", "b\n").Commit("Second");
        _repository.Git("rm", "--quiet", "--cached", "a.txt");
        _repository.WriteFile("b.txt", "stashed\n").Git("stash", "push", "--quiet");
        _repository.WriteFile("a.txt", "local\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<StashIndexConflictException>(() =>
            StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex: true, Token));

        refused.Output.ShouldContain("'a.txt'");
        _repository.Git("status", "--porcelain").ShouldBe(" M a.txt");

        (await StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex: false, Token)).Conflicts.ShouldBeFalse();
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("local\n");
        File.ReadAllText(_repository.FullPath("b.txt")).ShouldBe("stashed\n");
    }

    [Fact]
    public async Task ApplyAsync_LeavesAConflictInAChangedFileThatWasTakenOutOfTheIndex()
    {
        Assert.SkipUnless(InstalledGit.Version >= new GitVersion(2, 34, 0), "Older git writes the untracked files first.");
        _repository.WriteFile("a.txt", "changed\n");
        _repository.Git("rm", "--quiet", "--cached", "--force", "a.txt");
        _repository.Git("stash", "push", "--quiet", "--include-untracked");
        _repository.WriteFile("a.txt", "other\n").Commit("Other");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex: false, Token)).Conflicts.ShouldBeTrue();

        _repository.Git("stash", "list").ShouldNotBeEmpty();
    }

    [Theory]
    [InlineData("merge", "MERGE_HEAD")]
    [InlineData("cherry-pick", "CHERRY_PICK_HEAD")]
    [InlineData("revert", "REVERT_HEAD")]
    public async Task PushAsync_IsRefusedWhileAnOperationWaitsForItsCommit(string operation, string head)
    {
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.WriteFile("a.txt", "topic\n");
        _repository.Commit("Topic");
        if (operation == "revert")
        {
            _repository.WriteFile("a.txt", "later\n");
            _repository.Commit("Later");
        }
        else
        {
            _repository.Git("switch", "--quiet", "main");
            _repository.WriteFile("a.txt", "main\n");
            _repository.Commit("Main");
        }

        GitCli.Run(_repository.Path, null, operation, operation == "revert" ? "HEAD~1" : "topic").ExitCode.ShouldBe(1);
        _repository.WriteFile("a.txt", "resolved\n");
        _repository.Git("add", "a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<OperationNotStashableException>(() =>
            StashWriteService.PushAsync(Writer, context, message: null, includeUntracked: true, evenIfFiltered: false, Token));

        _repository.Git("status", "--porcelain").ShouldBe("M  a.txt");
        (await StashWriteService.PushPathsAsync(Writer, context, message: null, ["a.txt"], evenIfFiltered: false, Token)).ShouldBeTrue();
        _repository.TryGit("rev-parse", "--verify", head).ExitCode.ShouldBe(0);
    }

    /// <summary>git stores a file by the .gitattributes of the folder and brings it back by those of the index.</summary>
    [Theory]
    [InlineData("* eol=crlf\n", "* -text\n")]
    [InlineData("a.txt ident\n", "* -text\n")]
    public async Task PushAsync_RefusesFilesThatChangedAttributesDoNotBringBack(string committed, string changed)
    {
        const string content = "$Id: mine $\nmore\n";
        _repository.WriteFile(".gitattributes", committed).Commit("Attributes");
        _repository.WriteFile("a.txt", content);
        _repository.WriteFile(".gitattributes", changed);
        _repository.Git("stash", "push", "--quiet", "--", "a.txt");
        _repository.Git("stash", "pop", "--quiet");
        Read().ShouldNotBe(content);
        _repository.WriteFile("a.txt", content);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<PathNotStashableException>(PushAsync);

        refused.Message.ShouldBe(
            "Cannot stash a.txt: git would bring it back as .gitattributes said before you changed it. Stage .gitattributes first, or stash all changes.");
        Read().ShouldBe(content);
        _repository.Git("stash", "list").ShouldBeEmpty();

        _repository.Git("add", "--all", ".gitattributes");
        await PushAsync();
        await StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex: false, Token);
        Read().ShouldBe(content);

        string Read() => File.ReadAllText(_repository.FullPath("a.txt"));
        Task PushAsync() => StashWriteService.PushPathsAsync(Writer, context, null, ["a.txt"], evenIfFiltered: false, Token);
    }

    [Theory]
    [InlineData("a.txt", true)]
    [InlineData("a.txt", false)]
    [InlineData("new.txt", true)]
    public async Task ApplyAsync_KeepsAStashThatOnlyHasAStagedVersion(string file, bool isOnDisk)
    {
        _repository.WriteFile(file, "staged\n").Git("add", file);
        _repository.DeleteFile(file);
        if (isOnDisk)
        {
            _repository.WriteFile(file, "later\n");
        }

        _repository.Git("stash", "push", "--quiet");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failure = await Should.ThrowAsync<StashNotDroppedException>(() =>
            StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex: false, Token));

        failure.Message.ShouldBe(
            $"The changes of the stash are in the working tree. The stash is still in the list, because only it has the staged version of '{file}'. Delete it when you do not need that.");
        File.Exists(_repository.FullPath(file)).ShouldBe(isOnDisk);
        _repository.Git("show", "stash@{0}^2:" + file).ShouldBe("staged");
        _repository.Git("reset", "--quiet", "--hard");

        (await StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex: true, Token)).Conflicts.ShouldBeFalse();
        _repository.Git("show", ":" + file).ShouldBe("staged");
        _repository.Git("stash", "list").ShouldBeEmpty();
    }

    [Theory]
    [InlineData("b.txt", true)]
    [InlineData("b.txt", false)]
    [InlineData("new.txt", true)]
    [InlineData("new.txt", false)]
    public async Task ApplyAsync_KeepsWhatIsStagedWhenItRestoresTheIndex(string file, bool isOnDisk)
    {
        _repository.WriteFile("a.txt", "stashed\n").Git("add", "a.txt");
        _repository.Git("stash", "push", "--quiet");
        _repository.WriteFile(file, "staged\n").Git("add", file);
        _repository.DeleteFile(file);
        if (isOnDisk)
        {
            _repository.WriteFile(file, "later\n");
        }

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        Task ApplyAsync(bool restoreIndex) => StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex, Token);

        if (context.Capabilities.StashMergesIndex)
        {
            await ApplyAsync(restoreIndex: true);
            _repository.Git("show", ":a.txt").ShouldBe("stashed");
        }
        else
        {
            await Should.ThrowAsync<StashIndexConflictException>(() => ApplyAsync(restoreIndex: true));
            _repository.Git("show", ":" + file).ShouldBe("staged");
            await ApplyAsync(restoreIndex: false);
            _repository.Git("show", ":a.txt").ShouldBe("a");
        }

        _repository.Git("show", ":" + file).ShouldBe("staged");
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("stashed\n");
        _repository.Git("stash", "list").ShouldBeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_RestoresTheIndexWhenTheSameIsStaged()
    {
        _repository.WriteFile("a.txt", "stashed\n").Git("add", "a.txt");
        _repository.Git("stash", "push", "--quiet");
        _repository.WriteFile("a.txt", "stashed\n").Git("add", "a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex: true, Token);

        _repository.Git("status", "--porcelain").ShouldBe("M  a.txt");
        _repository.Git("stash", "list").ShouldBeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_BringsBackANewFileThatWasDeletedAfterItWasStaged()
    {
        _repository.WriteFile("new.txt", "staged\n").Git("add", "new.txt");
        _repository.DeleteFile("new.txt");
        _repository.Git("stash", "push", "--quiet");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StashWriteService.ApplyAsync(Writer, context, StashId(0), pop: true, restoreIndex: false, Token);

        File.ReadAllText(_repository.FullPath("new.txt")).ShouldBe("staged\n");
        _repository.Git("stash", "list").ShouldBeEmpty();
    }

    [Fact]
    public async Task DropAsync_DeletesTheStashWithThatCommit()
    {
        _repository.WriteFile("a.txt", "one\n");
        _repository.Git("stash", "push", "--quiet", "--message", "One");
        _repository.WriteFile("a.txt", "two\n");
        _repository.Git("stash", "push", "--quiet", "--message", "Two");
        var one = StashId(1);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StashWriteService.DropAsync(Writer, context, one, Token);

        _repository.Git("stash", "list", "--format=%gs").ShouldBe("On main: Two");
        await Should.ThrowAsync<StashNotFoundException>(() => StashWriteService.DropAsync(Writer, context, one, Token));
    }
}
