using Burl.Core.Branches;
using Burl.Core.Git;
using Burl.Core.Operations;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Stashes;
using Burl.Core.Storage;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.Writing;

/// <summary>git destroys content it takes for a deleted or unchanged file, without a word; Burl refuses the write instead.</summary>
public sealed class UnseenFilesTests : IDisposable
{
    private const string Mine = "mine\n";
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly SessionTempDirectory _temp = new();
    private readonly TestBackups _backups = new();
    private readonly string _stash;

    /// <summary>
    /// <c>main</c> and <c>topic</c> have diverged: <c>topic</c> changes <c>file.txt</c>, <c>folder/a.txt</c> and
    /// <c>topic.txt</c>, <c>main</c> only <c>main.txt</c>. <c>ahead</c> has one more commit than <c>main</c>.
    /// </summary>
    public UnseenFilesTests()
    {
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        foreach (var file in (string[])["file.txt", "folder/a.txt", "topic.txt", "main.txt", "settings.txt"])
        {
            _repository.WriteFile(file, "base\n");
        }

        _repository.Commit("Base");
        _repository.WriteFile("folder/a.txt", "stashed\n");
        _repository.Git("stash", "push", "--quiet");
        _stash = _repository.Git("rev-parse", "stash@{0}");
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.WriteFile("file.txt", "topic\n").WriteFile("folder/a.txt", "topic\n").WriteFile("topic.txt", "topic\n").Commit("Topic");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("main.txt", "main\n").Commit("Main");
        _repository.WriteFile("main.txt", "main 2\n").Commit("Main 2");
        _repository.Git("switch", "--quiet", "--create", "ahead");
        _repository.WriteFile("folder/a.txt", "ahead\n").Commit("Ahead");
        _repository.Git("switch", "--quiet", "main");
    }

    public void Dispose()
    {
        _backups.Dispose();
        _temp.Dispose();
        _repository.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RepositoryWriter Writer => Writers.Create();

    private string Read(string path) => File.ReadAllText(_repository.FullPath(path));

    private string State() => string.Join('\n', _repository.Git("status", "--porcelain=v2", "--branch", "--untracked-files=all", "--ignored"), _repository.Git("for-each-ref"), _repository.Git("ls-files", "-v"));

    /// <returns>The file with the only copy of its content.</returns>
    private string Place(string what)
    {
        switch (what)
        {
            case "folder in place of a file":
                _repository.DeleteFile("file.txt").WriteFile("file.txt/mine.txt", Mine);
                return "file.txt/mine.txt";
            case "ignored folder in place of a file":
                _repository.WriteFile(".git/info/exclude", "mine.txt\n").DeleteFile("file.txt").WriteFile("file.txt/mine.txt", Mine);
                return "file.txt/mine.txt";
            case "ignored file in place of a folder":
                _repository.WriteFile(".git/info/exclude", "/folder\n");
                goto case "file in place of a folder";
            case "file in place of a folder":
                _repository.DeleteFile("folder/a.txt");
                Directory.Delete(_repository.FullPath("folder"));
                _repository.WriteFile("folder", Mine);
                return "folder";
            case "repository in place of a file":
                _repository.DeleteFile("file.txt").WriteFile("file.txt/mine.txt", Mine);
                _repository.Git("init", "--quiet", "file.txt");
                return "file.txt/mine.txt";
            case "folder in place of a file marked as unchanged":
                _repository.Git("update-index", "--assume-unchanged", "file.txt");
                _repository.DeleteFile("file.txt").WriteFile("file.txt/mine.txt", Mine);
                return "file.txt/mine.txt";
            default:
                throw new ArgumentOutOfRangeException(nameof(what), what, null);
        }
    }

    private async Task DoAsync(string operation, RepositoryContext context)
    {
        switch (operation)
        {
            case "stash":
                await StashWriteService.PushAsync(Writer, context, message: null, includeUntracked: false, evenIfFiltered: false, Token);
                break;
            case "stash with untracked files":
                await StashWriteService.PushAsync(Writer, context, message: null, includeUntracked: true, evenIfFiltered: false, Token);
                break;
            case "refused merge":
                _repository.WriteFile("topic.txt", "changed\n");
                await OperationService.MergeAsync(Writer, context, "main", "refs/heads/topic", Timeout, Token);
                break;
            case "merge with a stash":
                _repository.Git("config", "merge.autoStash", "true");
                await OperationService.MergeAsync(Writer, context, "main", "refs/heads/ahead", Timeout, Token);
                break;
            case "rebase with a stash":
                _repository.Git("config", "rebase.autoStash", "true");
                await OperationService.RebaseAsync(Writer, context, "main", "refs/heads/topic", Timeout, Token);
                break;
            case "rebase of nothing with a stash":
                _repository.Git("config", "rebase.autoStash", "true");
                await OperationService.RebaseAsync(Writer, context, "main", _repository.Git("rev-parse", "main~1"), Timeout, Token);
                break;
            case "history edit with a stash":
                _repository.Git("config", "rebase.autoStash", "true");
                var (last, before) = (_repository.Git("rev-parse", "main"), _repository.Git("rev-parse", "main~1"));
                var edit = new HistoryEdit("main", last, [new(before, HistoryEditAction.Keep, "Reworded"), new(last, HistoryEditAction.Keep, null)], EvenIfPublished: false);
                await HistoryEditService.EditAsync(Writer, _temp, context, edit, Timeout, Token);
                break;
            case "switch":
                await BranchService.SwitchAsync(Writer, context, "topic", leftCommit: null, Token);
                break;
            case "reset":
                _repository.Git("switch", "--quiet", "ahead");
                await ResetService.ResetAsync(Writer, context, "ahead", _repository.Git("rev-parse", "ahead"), _repository.Git("rev-parse", "main"), ResetMode.Drop, evenIfPublished: false, Token);
                break;
            case "fast-forward":
                await OperationService.MergeAsync(Writer, context, "main", "refs/heads/ahead", Timeout, Token);
                break;
            case "cherry-pick":
                await OperationService.CherryPickAsync(Writer, context, "main", _repository.Git("rev-parse", "topic"), Timeout, Token);
                break;
            case "apply":
                await StashWriteService.ApplyAsync(Writer, context, _stash, pop: false, restoreIndex: false, Token);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(operation), operation, null);
        }
    }

    public static MatrixTheoryData<string, string> Resets { get; } = new(
        ["stash", "stash with untracked files", "refused merge", "merge with a stash", "rebase with a stash", "rebase of nothing with a stash", "history edit with a stash"],
        ["folder in place of a file", "ignored folder in place of a file", "ignored file in place of a folder", "repository in place of a file", "folder in place of a file marked as unchanged"]);

    [Theory]
    [MemberData(nameof(Resets))]
    public async Task CommandThatResetsTheWorkingTree_IsRefusedWhenSomethingIsInPlaceOfATrackedFile(string operation, string what)
    {
        var mine = Place(what);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var refs = _repository.Git("for-each-ref");

        var refused = await Should.ThrowAsync<FilesInTheWayException>(() => DoAsync(operation, context));

        refused.Paths.ShouldBe([mine.Split('/')[0]]);
        Read(mine).ShouldBe(Mine);
        _repository.Git("for-each-ref").ShouldBe(refs);
    }

    [Fact]
    public async Task FileInPlaceOfAFolder_IsNotStashedWhenGitDoesNotSeeThatTheFolderIsGone()
    {
        _repository.Git("update-index", "--assume-unchanged", "folder/a.txt");
        var mine = Place("file in place of a folder");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<FilesInTheWayException>(() => DoAsync("stash with untracked files", context));

        Read(mine).ShouldBe(Mine);
    }

    [Fact]
    public async Task FileInPlaceOfAFolder_IsStashedOnlyWithUntrackedFiles()
    {
        var mine = Place("file in place of a folder");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<FilesInTheWayException>(() => DoAsync("stash", context))).Paths.ShouldBe([mine]);
        Read(mine).ShouldBe(Mine);
        await DoAsync("stash with untracked files", context);
        Read("folder/a.txt").ShouldBe("base\n");
        var stash = _repository.Git("rev-parse", "stash@{0}");
        if (InstalledGit.Version < new GitVersion(2, 35, 0))
        {
            (await Should.ThrowAsync<Exception>(() => StashWriteService.ApplyAsync(Writer, context, stash, pop: true, restoreIndex: false, Token)))
                .ShouldBeOfType(context.Capabilities.StashWritesUntrackedLast ? typeof(GitRefusedException) : typeof(StashFilesInTheWayException));
            _repository.Git("show", "stash@{0}^3:" + mine).ShouldBe(Mine.TrimEnd());
            return;
        }

        await StashWriteService.ApplyAsync(Writer, context, stash, pop: true, restoreIndex: false, Token);

        Read(mine).ShouldBe(Mine);
    }

    [Theory]
    [InlineData("switch")]
    [InlineData("reset")]
    [InlineData("fast-forward")]
    [InlineData("cherry-pick")]
    [InlineData("apply")]
    public async Task LinkInPlaceOfAFolderWhoseFilesWouldBeWritten_RefusesTheWrite(string operation)
    {
        if (operation == "reset")
        {
            _repository.Git("switch", "--quiet", "ahead");
        }

        using var elsewhere = TestRepository.Create();
        Directory.Delete(_repository.FullPath("folder"), recursive: true);
        Directory.CreateSymbolicLink(_repository.FullPath("folder"), elsewhere.Path);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<FilesInTheWayException>(() => DoAsync(operation, context))).Paths.ShouldBe(["folder"]);

        new DirectoryInfo(_repository.FullPath("folder")).LinkTarget.ShouldBe(elsewhere.Path);
    }

    [Theory]
    [InlineData("switch", "main.txt")]
    [InlineData("fast-forward", "main.txt")]
    [InlineData("cherry-pick", "main.txt")]
    [InlineData("apply", "main.txt")]
    public async Task FolderInPlaceOfAFileThatIsNotWritten_DoesNotStopTheWrite(string operation, string file)
    {
        _repository.Git("branch", "--force", "topic", "main");
        _repository.Git("switch", "--quiet", "topic");
        _repository.WriteFile("file.txt", "topic\n").Commit("Topic on main");
        _repository.Git("switch", "--quiet", "main");
        _repository.DeleteFile(file).WriteFile(file + "/mine.txt", Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await DoAsync(operation, context);

        Read(file + "/mine.txt").ShouldBe(Mine);
    }

    [Fact]
    public async Task FolderWhoseFilesAreAllStaged_InPlaceOfAFile_IsStashed()
    {
        _repository.DeleteFile("file.txt").WriteFile("file.txt/mine.txt", Mine);
        _repository.Git("add", "--all");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        if (InstalledGit.Version < new GitVersion(2, 35, 0))
        {
            await Should.ThrowAsync<GitRefusedException>(() => DoAsync("stash", context));
            Read("file.txt/mine.txt").ShouldBe(Mine);
            return;
        }

        (await StashWriteService.PushAsync(Writer, context, message: null, includeUntracked: false, evenIfFiltered: false, Token)).ShouldBeTrue();
        Read("file.txt").ShouldBe("base\n");
        await StashWriteService.ApplyAsync(Writer, context, _repository.Git("rev-parse", "stash@{0}"), pop: true, restoreIndex: false, Token);

        Read("file.txt/mine.txt").ShouldBe(Mine);
    }

    [Theory]
    [InlineData("file.txt")]
    [InlineData("file.txt/mine.txt")]
    public async Task StashOfPaths_IsRefusedForAFolderInPlaceOfAFile_AndLeavesItAloneOtherwise(string path)
    {
        var mine = Place("folder in place of a file");
        _repository.WriteFile("main.txt", "changed\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = State();

        await Should.ThrowAsync<FilesInTheWayException>(() => StashWriteService.PushPathsAsync(Writer, context, message: null, [path, "main.txt"], evenIfFiltered: false, Token));
        State().ShouldBe(before);

        (await StashWriteService.PushPathsAsync(Writer, context, message: null, ["main.txt"], evenIfFiltered: false, Token)).ShouldBeTrue();
        Read(mine).ShouldBe(Mine);
        Read("main.txt").ShouldBe("main 2\n");
    }

    [Theory]
    [InlineData("new", "new/mine.txt")]
    [InlineData("new/a.txt", "new")]
    public async Task Stash_IsRefusedForUntrackedFilesInPlaceOfANewStagedFile_AndLeavesThemAloneOtherwise(string staged, string mine)
    {
        _repository.WriteFile(staged, "staged\n").Git("add", staged);
        _repository.DeleteFile(staged);
        if (Directory.Exists(_repository.FullPath(mine)))
        {
            Directory.Delete(_repository.FullPath(mine));
        }

        _repository.WriteFile(mine, Mine).WriteFile("main.txt", "changed\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = State();

        foreach (var includeUntracked in (bool[])[true, false])
        {
            (await Should.ThrowAsync<FilesInTheWayException>(() => StashWriteService.PushAsync(Writer, context, message: null, includeUntracked, evenIfFiltered: false, Token)))
                .Paths.ShouldBe(["new"]);
        }

        var refused = await Should.ThrowAsync<Exception>(() => StashWriteService.PushPathsAsync(Writer, context, message: null, [mine, "main.txt"], evenIfFiltered: false, Token));
        refused.ShouldBeOfType(staged == "new" ? typeof(FilesInTheWayException) : typeof(PathNotStashableException));

        State().ShouldBe(before);
        (await StashWriteService.PushPathsAsync(Writer, context, message: null, ["main.txt"], evenIfFiltered: false, Token)).ShouldBeTrue();
        Read(mine).ShouldBe(Mine);
        _repository.Git("show", ":" + staged).ShouldBe("staged");
    }

    [Theory]
    [InlineData("stash")]
    [InlineData("stash with untracked files")]
    [InlineData("merge with a stash")]
    public async Task ChangesOfAFileMarkedAsUnchanged_AreNotThrownAway(string operation)
    {
        _repository.Git("update-index", "--assume-unchanged", "settings.txt");
        _repository.WriteFile("settings.txt", Mine).WriteFile("main.txt", "changed\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var refs = _repository.Git("for-each-ref");

        var refused = await Should.ThrowAsync<MarkedFilesChangedException>(() => DoAsync(operation, context));

        refused.Paths.ShouldBe(["settings.txt"]);
        refused.Message.ShouldBe("Nothing was done: git was told not to look at changes of 'settings.txt' (git update-index --assume-unchanged or --skip-worktree) and could throw them away. Save them elsewhere, or remove the mark with --no-assume-unchanged or --no-skip-worktree.");
        Read("settings.txt").ShouldBe(Mine);
        Read("main.txt").ShouldBe("changed\n");
        _repository.Git("for-each-ref").ShouldBe(refs);
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
    }

    [Theory]
    [InlineData("--assume-unchanged", "file.txt", false)]
    [InlineData("--assume-unchanged", "settings.txt", true)]
    [InlineData("--skip-worktree", "settings.txt", true)]
    public async Task MergeAsync_IsRefusedOnlyWhenGitCouldRefuseIt(string mark, string marked, bool isMerged)
    {
        _repository.Git("update-index", mark, marked);
        _repository.WriteFile(marked, Mine).WriteFile("main.txt", "changed\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        Task MergeAsync() => OperationService.MergeAsync(Writer, context, "main", "refs/heads/topic", Timeout, Token);
        if (isMerged)
        {
            await MergeAsync();
            Read("topic.txt").ShouldBe("topic\n");
        }
        else
        {
            await Should.ThrowAsync<MarkedFilesChangedException>(MergeAsync);
        }

        Read(marked).ShouldBe(Mine);
        Read("main.txt").ShouldBe("changed\n");
    }

    /// <summary>git refuses the merge because of the skipped file and then drops the changes of the other one.</summary>
    [Fact]
    public async Task MergeThatChangesASkippedFile_IsRefused()
    {
        _repository.Git("update-index", "--skip-worktree", "file.txt");
        _repository.Git("update-index", "--assume-unchanged", "settings.txt");
        _repository.WriteFile("file.txt", Mine).WriteFile("settings.txt", Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<MarkedFilesChangedException>(() => OperationService.MergeAsync(Writer, context, "main", "refs/heads/topic", Timeout, Token))).Paths.ShouldBe(["file.txt"]);

        Read("file.txt").ShouldBe(Mine);
        Read("settings.txt").ShouldBe(Mine);
    }

    /// <summary>A renamed file that the picked commit deletes is in conflict, and git writes it again without looking at it.</summary>
    [Theory]
    [InlineData("cherry-pick")]
    [InlineData("rebase")]
    [InlineData("merge")]
    public async Task SkippedFileThatGetsIntoAConflict_KeepsItsChanges(string operation)
    {
        _repository.Git("switch", "--quiet", "--create", "side", "main");
        _repository.DeleteFile("folder/a.txt").Commit("Delete");
        _repository.Git("switch", "--quiet", "main");
        _repository.Git("mv", "folder", "renamed");
        _repository.Commit("Rename");
        _repository.Git("update-index", "--skip-worktree", "renamed/a.txt");
        _repository.WriteFile("renamed/a.txt", Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<MarkedFilesChangedException>(() => operation switch
        {
            "cherry-pick" => OperationService.CherryPickAsync(Writer, context, "main", _repository.Git("rev-parse", "side"), Timeout, Token),
            "rebase" => OperationService.RebaseAsync(Writer, context, "main", "refs/heads/side", Timeout, Token),
            _ => OperationService.MergeAsync(Writer, context, "main", "refs/heads/side", Timeout, Token),
        })).Paths.ShouldBe(["renamed/a.txt"]);

        Read("renamed/a.txt").ShouldBe(Mine);
    }

    [Fact]
    public async Task ChangesOfAFileMarkedAsUnchanged_StayWhenAMergeIsRefused()
    {
        _repository.Git("update-index", "--assume-unchanged", "settings.txt");
        _repository.WriteFile("settings.txt", Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<LocalChangesInTheWayException>(() => DoAsync("refused merge", context))).Paths.ShouldBe(["topic.txt"]);

        Read("settings.txt").ShouldBe(Mine);
        Read("topic.txt").ShouldBe("changed\n");
    }

    [Fact]
    public async Task MergeAsync_SeesThatAMarkedFileFollowsARename()
    {
        _repository.Git("mv", "file.txt", "renamed.txt");
        _repository.Commit("Rename");
        _repository.Git("update-index", "--assume-unchanged", "renamed.txt");
        _repository.WriteFile("renamed.txt", Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<MarkedFilesChangedException>(() => OperationService.MergeAsync(Writer, context, "main", "refs/heads/topic", Timeout, Token));

        Read("renamed.txt").ShouldBe(Mine);
    }

    /// <summary>
    /// git moves the file away because the other side has a folder of its name. When it cannot, it gives up the merge with a
    /// hard reset, which also drops the changes of other files that it does not see.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task MergeAsync_KeepsChangesOfANewFileInPlaceOfAFolder(bool deletes, bool isSeen)
    {
        _repository.Git("switch", "--quiet", "--create", "side", "main");
        _repository.WriteFile("new/deep/a.txt", "side\n");
        if (deletes)
        {
            _repository.DeleteFile("topic.txt");
        }

        _repository.Commit("Folder");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("new", "file\n").Commit("File");
        _repository.Git("update-index", "--assume-unchanged", isSeen ? "settings.txt" : "new");
        _repository.WriteFile("new", Mine).WriteFile(isSeen ? "settings.txt" : "new", Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        Task MergeAsync() => OperationService.MergeAsync(Writer, context, "main", "refs/heads/side", Timeout, Token);
        (isSeen
            ? (await Should.ThrowAsync<LocalChangesInTheWayException>(MergeAsync)).Paths
            : (await Should.ThrowAsync<MarkedFilesChangedException>(MergeAsync)).Paths).ShouldBe(["new"]);

        Read("new").ShouldBe(Mine);
        Read(isSeen ? "settings.txt" : "new").ShouldBe(Mine);
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
    }

    /// <summary>git finds only during the merge that the new file belongs into the renamed folder, and gives up with a hard reset.</summary>
    [Theory]
    [InlineData("--assume-unchanged")]
    [InlineData("--skip-worktree")]
    [InlineData(null)]
    public async Task MergeAsync_IsNotStartedWhenAFileWithChangesFollowsARenamedFolder(string? mark)
    {
        _repository.WriteFile("lib/a.txt", "a\n").WriteFile("lib/b.txt", "b\n").Commit("Folder");
        _repository.Git("switch", "--quiet", "--create", "side");
        _repository.Git("mv", "lib", "app");
        _repository.Commit("Rename");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("lib/new.txt", "new\n").Commit("New");
        if (mark is not null)
        {
            _repository.Git("update-index", mark, "settings.txt");
        }

        _repository.WriteFile("lib/new.txt", "changed\n").WriteFile("settings.txt", Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<LocalChangesInTheWayException>(() => OperationService.MergeAsync(Writer, context, "main", "refs/heads/side", Timeout, Token)))
            .Paths.ShouldBe(["lib/new.txt"]);

        Read("settings.txt").ShouldBe(Mine);
        Read("lib/new.txt").ShouldBe("changed\n");
    }

    /// <summary>git moves the file away and leaves the changed one, and gives up when the file has changes.</summary>
    [Fact]
    public async Task MergeAsync_IsNotStartedWhenAFileWithChangesIsInPlaceOfAChangedFolder()
    {
        _repository.WriteFile("lib/a.txt", "a\n").WriteFile("lib/b.txt", "b\n").Commit("Folder");
        _repository.Git("switch", "--quiet", "--create", "side");
        _repository.WriteFile("lib/b.txt", "side\n").Commit("Change");
        _repository.Git("switch", "--quiet", "main");
        _repository.Git("rm", "-r", "--quiet", "lib");
        _repository.WriteFile("lib", "file\n").Commit("File");
        _repository.WriteFile("lib", Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<LocalChangesInTheWayException>(() => OperationService.MergeAsync(Writer, context, "main", "refs/heads/side", Timeout, Token)))
            .Paths.ShouldBe(["lib"]);

        Read("lib").ShouldBe(Mine);
    }

    /// <summary><c>git diff</c> gives up looking for so many renamed files, and a merge finds them.</summary>
    [Fact]
    public async Task MergeAsync_IsNotStartedWhenARenamedFileWithChangesIsOneOfVeryMany()
    {
        const int Count = TreeChanges.RenameLimit + 1;
        static string ContentOf(int number) => string.Join('\n', Enumerable.Range(number * 1000, 12)) + '\n';
        for (var number = 1; number <= Count; number++)
        {
            _repository.WriteFile($"lib/{number}.txt", ContentOf(number));
        }

        _repository.Commit("Files");
        _repository.Git("switch", "--quiet", "--create", "side");
        _repository.WriteFile("lib/1.txt", ContentOf(1) + "side\n").Commit("Change");
        _repository.Git("switch", "--quiet", "main");
        for (var number = 1; number <= Count; number++)
        {
            File.Delete(_repository.FullPath($"lib/{number}.txt"));
            _repository.WriteFile($"lib/{number}.md", $"{number}\n" + ContentOf(number));
        }

        _repository.Commit("Rename");
        _repository.WriteFile("lib/1.md", Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<LocalChangesInTheWayException>(() => OperationService.MergeAsync(Writer, context, "main", "refs/heads/side", Timeout, Token)))
            .Paths.ShouldBe(["lib/1.md"]);

        Read("lib/1.md").ShouldBe(Mine);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MergeAsync_ComparesTheNameOfAFolderLikeGit(bool ignoresCase)
    {
        Assert.SkipWhen(File.Exists(_repository.FullPath(".GIT/HEAD")) && !ignoresCase, "The file system takes the names for the same.");
        _repository.Git("config", "core.ignoreCase", ignoresCase ? "true" : "false");
        _repository.Git("switch", "--quiet", "--create", "side", "main");
        _repository.WriteFile("new/a.txt", "side\n").Commit("Folder");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("New", "file\n").Commit("File");
        _repository.Git("update-index", "--assume-unchanged", "New");
        _repository.WriteFile("New", Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        Task MergeAsync() => OperationService.MergeAsync(Writer, context, "main", "refs/heads/side", Timeout, Token);
        if (ignoresCase)
        {
            await Should.ThrowAsync<MarkedFilesChangedException>(MergeAsync);
        }
        else
        {
            await MergeAsync();
        }

        Read("New").ShouldBe(Mine);
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
    }

    [Fact]
    public async Task MarkedFileWithoutChanges_DoesNotStopAStash()
    {
        _repository.Git("config", "core.autocrlf", "true");
        _repository.Git("update-index", "--assume-unchanged", "settings.txt", "file.txt", "folder/a.txt");
        _repository.WriteFile("settings.txt", "base\r\n").WriteFile("main.txt", "changed\n").DeleteFile("folder/a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await StashWriteService.PushAsync(Writer, context, message: null, includeUntracked: false, evenIfFiltered: false, Token)).ShouldBeTrue();
    }

    [Fact]
    public async Task SkippedFile_KeepsItsChangesInAStash()
    {
        _repository.Git("update-index", "--skip-worktree", "settings.txt");
        _repository.WriteFile("settings.txt", Mine).WriteFile("main.txt", "changed\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await StashWriteService.PushAsync(Writer, context, message: null, includeUntracked: false, evenIfFiltered: false, Token)).ShouldBeTrue();

        Read("settings.txt").ShouldBe(Mine);
    }

    [Fact]
    public async Task MarkedLink_IsComparedByItsTarget()
    {
        File.CreateSymbolicLink(_repository.FullPath("link"), "main.txt");
        _repository.Commit("Link");
        _repository.Git("update-index", "--assume-unchanged", "link");
        _repository.WriteFile("main.txt", "changed\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await StashWriteService.PushAsync(Writer, context, message: null, includeUntracked: false, evenIfFiltered: false, Token)).ShouldBeTrue();
        _repository.WriteFile("main.txt", "changed\n").DeleteFile("link");
        File.CreateSymbolicLink(_repository.FullPath("link"), "topic.txt");

        (await Should.ThrowAsync<MarkedFilesChangedException>(() => DoAsync("stash", context))).Paths.ShouldBe(["link"]);
    }

    /// <summary>A rebase or merge of <c>main</c> that stopped at a conflict in <c>topic.txt</c>.</summary>
    private void Stop(string operation)
    {
        _repository.WriteFile("topic.txt", "main\n").Commit("Conflict");
        _repository.TryGit(operation, "topic").ExitCode.ShouldBe(1);
    }

    [Theory]
    [InlineData("--assume-unchanged")]
    [InlineData("--skip-worktree")]
    public async Task AbortAsync_KeepsACopyOfAMarkedFile(string mark)
    {
        Stop("rebase");
        _repository.Git("update-index", mark, "settings.txt");
        _repository.WriteFile("settings.txt", Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await OperationSteps.AbortAsync(Writer, _backups.Store, context, withoutBackup: false, Token);

        if (Read("settings.txt") != Mine)
        {
            var kept = (await DiscardService.ListAsync(Writer, _backups.Store, context, Token)).ShouldHaveSingleItem();
            await DiscardService.UndoAsync(Writer, _backups.Store, context, kept.BackupId, Token);
        }

        Read("settings.txt").ShouldBe(Mine);
    }

    [Theory]
    [InlineData("rebase", "main.txt", false)]
    [InlineData("merge", "main.txt", true)]
    [InlineData("merge", "file.txt", false)]
    public async Task AbortAsync_WithAFolderInPlaceOfAFile_IsRefusedWhenGitWouldWriteTheFile(string operation, string file, bool isAborted)
    {
        Stop(operation);
        _repository.DeleteFile(file).WriteFile(file + "/mine.txt", Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        Task AbortAsync() => OperationSteps.AbortAsync(Writer, _backups.Store, context, withoutBackup: false, Token);
        if (isAborted)
        {
            await AbortAsync();
        }
        else
        {
            (await Should.ThrowAsync<FilesInTheWayException>(AbortAsync)).Paths.ShouldBe([file]);
        }

        Read(file + "/mine.txt").ShouldBe(Mine);
    }

    [Fact]
    public async Task TakeSideAsync_IsRefusedWhenAFolderIsInPlaceOfTheFile()
    {
        Stop("merge");
        _repository.DeleteFile("topic.txt").WriteFile("topic.txt/mine.txt", Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<FilesInTheWayException>(() =>
            OperationService.TakeSideAsync(Writer, _backups.Store, context, ["topic.txt"], ConflictSide.Head, withoutBackup: false, Token));

        refused.Paths.ShouldBe(["topic.txt"]);
        Read("topic.txt/mine.txt").ShouldBe(Mine);
    }
}
