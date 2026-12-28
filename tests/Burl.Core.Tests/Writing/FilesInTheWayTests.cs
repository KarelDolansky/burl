using Burl.Core.Branches;
using Burl.Core.Git;
using Burl.Core.Operations;
using Burl.Core.Remotes;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Stashes;
using Burl.Core.Storage;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.Writing;

/// <summary>git overwrites ignored files without a word; Burl refuses the write instead.</summary>
public sealed class FilesInTheWayTests : IDisposable
{
    private const string Mine = "mine\n";
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly SessionTempDirectory _temp = new();
    private readonly TestBackups _backups = new();
    private readonly string _base;
    private readonly string _untracked;
    private readonly string _stash;

    /// <summary>
    /// <c>.env</c> was tracked: branch <c>old</c> still has it as in the first commit, <c>changed</c> changes it and
    /// <c>main</c> stopped tracking it. The one in the working tree is in no commit.
    /// </summary>
    public FilesInTheWayTests()
    {
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        _repository.WriteFile(".env", "old\n").WriteFile("a.txt", "a\n");
        _base = _repository.Commit("Base");
        _repository.WriteFile(".env", "stashed\n");
        _repository.Git("stash", "push", "--quiet");
        _stash = _repository.Git("rev-parse", "stash@{0}");
        _repository.Git("switch", "--quiet", "--create", "old");
        _repository.WriteFile("b.txt", "b\n").Commit("Old");
        _repository.Git("switch", "--quiet", "--create", "changed", "main");
        _repository.WriteFile(".env", "changed\n").Commit("Changed");
        _repository.Git("switch", "--quiet", "main");
        _repository.Git("rm", "--quiet", "--cached", ".env");
        _untracked = _repository.WriteFile(".gitignore", ".env\n*.key\n").Commit("Stop tracking the settings");
        _repository.WriteFile("c.txt", "c\n").Commit("Last");
        _repository.WriteFile(".env", Mine);
    }

    public void Dispose()
    {
        _backups.Dispose();
        _temp.Dispose();
        _repository.Dispose();
    }

    public static MatrixTheoryData<string, bool, bool> StagedInPlace { get; } = new(
        ["switch", "detach", "create", "reset", "fast-forward", "pull", "pull with rebase", "switch without commits", "merge without commits"], [true, false], [true, false]);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RepositoryWriter Writer => Writers.Create();

    private string Head() => _repository.Git("rev-parse", "HEAD");

    private string Read(string path) => File.ReadAllText(_repository.FullPath(path));

    private string State() => string.Join('\n', Head(), _repository.Git("status", "--porcelain=v2", "--branch"), _repository.Git("for-each-ref"));

    private async Task DoAsync(string operation, RepositoryContext context)
    {
        switch (operation)
        {
            case "switch":
                await BranchService.SwitchAsync(Writer, context, "old", leftCommit: null, Token);
                break;
            case "detach":
                await BranchService.DetachAsync(Writer, context, _base, leftCommit: null, Token);
                break;
            case "create":
                await BranchService.CreateAsync(Writer, context, "topic", "refs/heads/old", switchTo: true, leftCommit: null, Token);
                break;
            case "reset":
                await ResetService.ResetAsync(Writer, context, "main", Head(), _base, ResetMode.Drop, evenIfPublished: false, Token);
                break;
            case "merge":
                await OperationService.MergeAsync(Writer, context, "main", "refs/heads/changed", Timeout, Token);
                break;
            case "rebase":
                await OperationService.RebaseAsync(Writer, context, "main", "refs/heads/old", Timeout, Token);
                break;
            case "cherry-pick":
                await OperationService.CherryPickAsync(Writer, context, "main", _repository.Git("rev-parse", "changed"), Timeout, Token);
                break;
            case "revert":
                await OperationService.RevertAsync(Writer, context, "main", _untracked, Timeout, Token);
                break;
            case "history edit":
                var steps = new HistoryEditStep[] { new(Head(), HistoryEditAction.Keep, null), new(_untracked, HistoryEditAction.Keep, null) };
                await HistoryEditService.EditAsync(Writer, _temp, context, new HistoryEdit("main", Head(), steps, EvenIfPublished: false), Timeout, Token);
                break;
            case "stash":
                await StashWriteService.ApplyAsync(Writer, context, _stash, pop: true, restoreIndex: false, Token);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(operation), operation, null);
        }
    }

    [Theory]
    [InlineData("switch")]
    [InlineData("detach")]
    [InlineData("create")]
    [InlineData("reset")]
    [InlineData("merge")]
    [InlineData("rebase")]
    [InlineData("cherry-pick")]
    [InlineData("revert")]
    [InlineData("history edit")]
    [InlineData("stash")]
    public async Task IgnoredFileThatWouldBeOverwritten_RefusesTheWriteAndChangesNothing(string operation)
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = State();

        var refused = await Should.ThrowAsync<FilesInTheWayException>(() => DoAsync(operation, context));

        refused.Paths.ShouldBe([".env"]);
        refused.Message.ShouldBe("Nothing was done: git could overwrite '.env', which is in no commit. Move, rename or delete it first.");
        Read(".env").ShouldBe(Mine);
        State().ShouldBe(before);
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
    }

    [Theory]
    [InlineData("switch")]
    [InlineData("detach")]
    [InlineData("create")]
    [InlineData("reset")]
    [InlineData("rebase")]
    [InlineData("revert")]
    [InlineData("history edit")]
    public async Task WithoutTheIgnoredFile_TheWriteIsDone(string operation)
    {
        _repository.DeleteFile(".env");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = State();

        await DoAsync(operation, context);

        State().ShouldNotBe(before);
    }

    [Fact]
    public async Task MergeAsync_OfABranchThatDidNotChangeTheFile_LeavesItAlone()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await OperationService.MergeAsync(Writer, context, "main", "refs/heads/old", Timeout, Token);

        _repository.Git("ls-files").ShouldBe(".gitignore\na.txt\nb.txt\nc.txt");
        Read(".env").ShouldBe(Mine);
    }

    [Theory]
    [InlineData("switch")]
    [InlineData("merge")]
    public async Task BranchWithoutCommits_IsCheckedToo(string operation)
    {
        _repository.DeleteFile(".env");
        _repository.Git("switch", "--quiet", "--orphan", "empty");
        _repository.WriteFile(".git/info/exclude", ".env\n").WriteFile(".env", Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<FilesInTheWayException>(() => operation == "merge"
            ? OperationService.MergeAsync(Writer, context, "empty", "refs/heads/old", Timeout, Token)
            : BranchService.SwitchAsync(Writer, context, "old", leftCommit: null, Token));

        refused.Paths.ShouldBe([".env"]);
        Read(".env").ShouldBe(Mine);
    }

    [Fact]
    public async Task RebaseAsync_OntoACommitTheBranchIsOnAlready_LeavesTheFileAlone()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = State();

        await OperationService.RebaseAsync(Writer, context, "main", _base, Timeout, Token);

        State().ShouldBe(before);
        Read(".env").ShouldBe(Mine);
    }

    [Theory]
    [InlineData("old")]
    [InlineData("main")]
    public async Task StagedRemoval_DoesNotStopASwitchBetweenCommitsWithTheSameFile(string start)
    {
        _repository.DeleteFile(".env");
        _repository.Git("switch", "--quiet", "old");
        _repository.Git("branch", "--force", "main", "old~1");
        _repository.Git("rm", "--quiet", "--cached", ".env");
        _repository.WriteFile(".gitignore", ".env\n").WriteFile(".env", Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await BranchService.CreateAsync(Writer, context, "untrack", "refs/heads/" + start, switchTo: true, leftCommit: null, Token);

        _repository.Git("status", "--porcelain").ShouldBe("D  .env\n?? .gitignore");
        Read(".env").ShouldBe(Mine);
    }

    [Fact]
    public async Task CherryPickAsync_OfTheCommitThatStopsTrackingTheFile_LeavesItAlone()
    {
        _repository.DeleteFile(".env");
        _repository.Git("switch", "--quiet", "--orphan", "other");
        _repository.WriteFile("d.txt", "d\n").Commit("Other");
        _repository.WriteFile(".git/info/exclude", ".env\n").WriteFile(".env", Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await OperationService.CherryPickAsync(Writer, context, "other", _untracked, Timeout, Token);

        _repository.Git("ls-files").ShouldBe(".gitignore\nd.txt");
        Read(".env").ShouldBe(Mine);
    }

    [Fact]
    public async Task RebaseAsync_ChecksAFileThatOneCommitAddsAndALaterOneRemoves()
    {
        _repository.DeleteFile(".env");
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.WriteFile("dev.key", "topic\n");
        _repository.Git("add", "--force", "dev.key");
        _repository.Commit("Add a key by mistake");
        _repository.Git("rm", "--quiet", "dev.key");
        _repository.Commit("Remove the key");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("e.txt", "e\n").Commit("More");
        _repository.Git("switch", "--quiet", "topic");
        _repository.WriteFile("dev.key", Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<FilesInTheWayException>(() =>
            OperationService.RebaseAsync(Writer, context, "topic", "refs/heads/main", Timeout, Token));

        refused.Paths.ShouldBe(["dev.key"]);
        Read("dev.key").ShouldBe(Mine);
    }

    [Theory]
    [InlineData("local", "local/a.txt", "local")]
    [InlineData("local/deep/mine.txt", "local/deep", "local/deep")]
    [InlineData("local/mine.txt", "local/other.txt", null)]
    public async Task SwitchAsync_ChecksDirectoriesInPlaceOfFilesAndTheOtherWayRound(string ignored, string inCommit, string? inTheWay)
    {
        _repository.DeleteFile(".env");
        _repository.Git("switch", "--quiet", "--create", "with-file");
        _repository.WriteFile(inCommit, "committed\n").Commit("Add");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile(".git/info/exclude", "/local\n").WriteFile(ignored, Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var switching = BranchService.SwitchAsync(Writer, context, "with-file", leftCommit: null, Token);

        if (inTheWay is null)
        {
            await switching;
        }
        else
        {
            (await Should.ThrowAsync<FilesInTheWayException>(() => switching)).Paths.ShouldBe([inTheWay]);
        }

        Read(ignored).ShouldBe(Mine);
    }

    [Fact]
    public async Task SwitchAsync_FromFilesOfADirectoryToAFile_IsNotStoppedByTrackedFiles()
    {
        _repository.DeleteFile(".env");
        _repository.Git("switch", "--quiet", "--create", "file");
        _repository.WriteFile("thing", "file\n").Commit("File");
        _repository.Git("switch", "--quiet", "--create", "directory", "main");
        _repository.WriteFile("thing/one.txt", "1\n").WriteFile("thing/deep/two.txt", "2\n").Commit("Directory");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await BranchService.SwitchAsync(Writer, context, "file", leftCommit: null, Token);

        Read("thing").ShouldBe("file\n");
    }

    /// <summary>git drops it without a word, from the index and from the disk.</summary>
    [Theory]
    [MemberData(nameof(StagedInPlace))]
    public async Task AStagedFile_IsNotDroppedForAFolderInItsPlaceOrTheOtherWayRound(string operation, bool isFolder, bool isOnDisk)
    {
        var (staged, coming) = isFolder ? ("thing/deep/a.txt", "thing") : ("thing", "thing/deep/a.txt");
        PrepareToBring(operation, coming);
        _repository.WriteFile(staged, Mine).Git("add", staged);
        if (!isOnDisk)
        {
            _repository.DeleteFile(staged);
        }

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = _repository.Git("status", "--porcelain=v2");

        var refused = await Should.ThrowAsync<FilesInTheWayException>(() => BringAsync(operation, context));

        refused.Paths.ShouldBe([staged]);
        refused.Message.ShouldStartWith(operation == "reset" && !isOnDisk
            ? $"Nothing was done: '{staged}' changed after it was staged, and git would drop what is staged."
            : $"Nothing was done: git would drop '{staged}', because a folder is in place of a file there, or the other way round. What you staged is in no commit. Commit or stash it first.");
        _repository.Git("status", "--porcelain=v2").ShouldBe(before);
        _repository.Git("show", ":" + staged).ShouldBe(Mine.TrimEnd());
        File.Exists(_repository.FullPath(staged)).ShouldBe(isOnDisk);

        _repository.Git("rm", "--quiet", "--force", staged);
        _repository.WriteFile("other.txt", Mine).Git("add", "other.txt");
        await BringAsync(operation, context);
        Read(coming).ShouldBe("coming\n");
        Read("other.txt").ShouldBe(Mine);
    }

    /// <summary>A path is nothing, a file or a folder in HEAD, the index and the other commit.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("thing=1")]
    [InlineData("thing/a=1")]
    public async Task WhatIsStaged_SurvivesASwitchWhereverAFolderIsInPlaceOfAFile(string head)
    {
        string[] commits = ["", "thing=1", "thing=2", "thing/a=1", "thing/a=2", "thing/b=1"];
        string[] stagedFiles = ["thing", "thing/a", "thing/b"];
        var ids = commits.ToDictionary(files => files, CommitOf);
        var mineId = _repository.WriteFile("mine.tmp", Mine).Git("hash-object", "mine.tmp");
        _repository.DeleteFile("mine.tmp");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var refusals = 0;
        foreach (var (staged, target) in stagedFiles.SelectMany(staged => commits.Select(target => (staged, target))))
        {
            Stage(staged);
            try
            {
                await BranchService.DetachAsync(Writer, context, ids[target], leftCommit: Head(), Token);
            }
            catch (FilesInTheWayException refused)
            {
                refusals++;
                refused.Paths.ShouldBe([staged]);
                IsStaged(staged).ShouldBeTrue();
                var isDone = GitCli.Run(_repository.Path, null, "switch", "--quiet", "--detach", ids[target]).ExitCode == 0;
                (isDone && IsStaged(staged)).ShouldBeFalse($"git keeps {staged} on the way from '{head}' to '{target}'");
                continue;
            }
            catch (GitRefusedException)
            {
            }

            IsStaged(staged).ShouldBeTrue($"{staged} on the way from '{head}' to '{target}'");
        }

        refusals.ShouldBeGreaterThan(0);

        string CommitOf(string files)
        {
            Reset(_untracked);
            if (files.Split('=') is [var file, var content])
            {
                _repository.WriteFile(file, content);
            }

            _repository.Git("add", "--all");
            _repository.Git("commit", "--quiet", "--allow-empty", "--message", "Thing");
            return Head();
        }

        void Stage(string file)
        {
            Reset(ids[head]);
            _repository.Git("rm", "--quiet", "-r", "--ignore-unmatch", "thing");
            _repository.WriteFile(file, Mine).Git("add", "--all");
        }

        void Reset(string commit)
        {
            _repository.Git("reset", "--quiet", "--hard");
            _repository.Git("switch", "--quiet", "--detach", commit);
        }

        bool IsStaged(string file) => _repository.Git("ls-files", "--stage", file).Contains(mineId, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("thing/a.txt", "thing")]
    [InlineData("thing", "thing/a.txt")]
    public async Task AMergeOfAFolderInPlaceOfAStagedFileOrTheOtherWayRound_NamesTheStagedFile(string staged, string coming)
    {
        PrepareToBring("merge", coming);
        _repository.WriteFile("f.txt", "f\n").Commit("More");
        _repository.WriteFile(staged, Mine).Git("add", staged);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<LocalChangesInTheWayException>(() => BringAsync("merge", context))).Paths.ShouldBe([staged]);
    }

    /// <summary>git brings back what it put aside without the index.</summary>
    [Theory]
    [InlineData("merge", true)]
    [InlineData("fast-forward", false)]
    [InlineData("pull", true)]
    [InlineData("pull with rebase", true)]
    [InlineData("rebase", true)]
    [InlineData("rebase", false)]
    [InlineData("history edit", true)]
    public async Task AnAutomaticStash_DoesNotLoseAStagedVersionThatTheFileDoesNotHaveAnyMore(string operation, bool isOnDisk)
    {
        PrepareToBring(operation, "new.txt");
        if (operation is "merge" or "rebase" or "history edit")
        {
            _repository.WriteFile("f.txt", "f\n").Commit("More");
            _repository.WriteFile("g.txt", "g\n").Commit("Even more");
        }

        _repository.Git("config", operation is "merge" or "fast-forward" or "pull" ? "merge.autoStash" : "rebase.autoStash", "true");
        _repository.WriteFile("a.txt", Mine).Git("add", "a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        if (isOnDisk)
        {
            _repository.WriteFile("a.txt", "later\n");
        }
        else
        {
            _repository.DeleteFile("a.txt");
        }

        var refused = await Should.ThrowAsync<FilesInTheWayException>(WriteAsync);

        refused.Paths.ShouldBe(["a.txt"]);
        refused.Message.ShouldContain("changed after it was staged");
        _repository.Git("show", ":a.txt").ShouldBe(Mine.TrimEnd());

        _repository.WriteFile("a.txt", Mine);
        await WriteAsync();
        Read("a.txt").ShouldBe(Mine);

        Task WriteAsync() => operation switch
        {
            "rebase" => OperationService.RebaseAsync(Writer, context, "work", "refs/heads/coming", Timeout, Token),
            "history edit" => HistoryEditService.EditAsync(
                Writer,
                _temp,
                context,
                new HistoryEdit(
                    "work",
                    Head(),
                    [new(_repository.Git("rev-parse", "HEAD~"), HistoryEditAction.Keep, Message: null), new(Head(), HistoryEditAction.Drop, Message: null)],
                    EvenIfPublished: false),
                Timeout,
                Token),
            _ => BringAsync(operation, context),
        };
    }

    [Fact]
    public async Task AStagedFolderInPlaceOfAFile_StaysWhenTheOtherCommitHasTheSameFile()
    {
        PrepareToBring("reset", "new.txt");
        _repository.Git("rm", "--quiet", "a.txt");
        _repository.WriteFile("a.txt/deep.txt", Mine).Git("add", "a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await BringAsync("switch", context);

        Read("a.txt/deep.txt").ShouldBe(Mine);
        Read("new.txt").ShouldBe("coming\n");
        _repository.Git("status", "--porcelain").ShouldBe("D  a.txt\nA  a.txt/deep.txt");
    }

    /// <summary>Makes the branch <c>coming</c> with a file that the current branch does not have.</summary>
    private void PrepareToBring(string operation, string file)
    {
        _repository.DeleteFile(".env");
        _repository.Git("switch", "--quiet", "--create", "coming");
        _repository.WriteFile(file, "coming\n").Commit("Coming");
        if (operation == "reset")
        {
            _repository.Git("switch", "--quiet", "--create", "work");
            _repository.Git("rm", "--quiet", file);
            _repository.Commit("Remove it");
        }
        else if (operation.EndsWith("without commits", StringComparison.Ordinal))
        {
            _repository.Git("switch", "--quiet", "--orphan", "work");
        }
        else
        {
            _repository.Git("switch", "--quiet", "--create", "work", "main");
        }

        if (operation.StartsWith("pull", StringComparison.Ordinal))
        {
            _repository.Git("remote", "add", "origin", _repository.Path);
            _repository.Git("fetch", "--quiet");
            _repository.Git("branch", "--quiet", "--set-upstream-to", "origin/coming");
        }
    }

    private Task BringAsync(string operation, RepositoryContext context) => operation switch
    {
        "switch" or "switch without commits" => BranchService.SwitchAsync(Writer, context, "coming", leftCommit: null, Token),
        "detach" => BranchService.DetachAsync(Writer, context, _repository.Git("rev-parse", "coming"), leftCommit: null, Token),
        "create" => BranchService.CreateAsync(Writer, context, "topic", "refs/heads/coming", switchTo: true, leftCommit: null, Token),
        "reset" => ResetService.ResetAsync(Writer, context, "work", Head(), _repository.Git("rev-parse", "coming"), ResetMode.Drop, evenIfPublished: false, Token),
        "pull" => RemoteService.PullAsync(Writers.CreateTrusting(), context, "work", PullMode.Default, progress: null, Timeout, Token),
        "pull with rebase" => RemoteService.PullAsync(Writers.CreateTrusting(), context, "work", PullMode.Rebase, progress: null, Timeout, Token),
        _ => OperationService.MergeAsync(Writer, context, "work", "refs/heads/coming", Timeout, Token),
    };

    [Fact]
    public async Task SwitchAsync_ToAFileRenamedOnlyInCase_IsNotStopped()
    {
        _repository.DeleteFile(".env");
        _repository.WriteFile("readme.md", "text\n").Commit("Readme");
        _repository.Git("switch", "--quiet", "--create", "renamed");
        _repository.Git("mv", "readme.md", "README.md");
        _repository.Commit("Rename");
        _repository.Git("switch", "--quiet", "main");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await BranchService.SwitchAsync(Writer, context, "renamed", leftCommit: null, Token);

        _repository.Git("ls-files", "README.md").ShouldBe("README.md");
        _repository.Git("status", "--porcelain").ShouldBeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SwitchAsync_ToASubmodule_IsStoppedByAFileButNotByItsDirectory(bool isFile)
    {
        _repository.DeleteFile(".env");
        _repository.Git("switch", "--quiet", "--create", "with-submodule");
        _repository.Git("update-index", "--add", "--cacheinfo", $"160000,{_base},library");
        _repository.Git("commit", "--quiet", "--message", "Add a submodule");
        _repository.Git("switch", "--quiet", "main");
        Directory.CreateDirectory(_repository.FullPath("library"));
        var file = "library/mine.txt";
        if (isFile)
        {
            Directory.Delete(_repository.FullPath("library"));
            file = "library";
        }

        _repository.WriteFile(".git/info/exclude", "library\n").WriteFile(file, Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var switching = BranchService.SwitchAsync(Writer, context, "with-submodule", leftCommit: null, Token);

        if (isFile)
        {
            (await Should.ThrowAsync<FilesInTheWayException>(() => switching)).Paths.ShouldBe(["library"]);
        }
        else
        {
            await switching;
        }

        Read(file).ShouldBe(Mine);
    }

    [Theory]
    [InlineData("merge", "renames", "adds")]
    [InlineData("merge", "adds", "renames")]
    [InlineData("merge", "renames-to-root", "adds")]
    [InlineData("rebase", "adds", "renames")]
    [InlineData("rebase", "renames", "adds")]
    [InlineData("cherry-pick", "renames", "adds")]
    [InlineData("revert", "renames", "adds")]
    [InlineData("stash", "renames", "adds")]
    public async Task FileThatFollowsARenamedDirectory_IsLookedForInTheNewOne(string operation, string current, string other)
    {
        PrepareRenamedDirectory();
        _repository.Git("switch", "--quiet", current);
        var file = current == "renames-to-root" ? "dev.key" : "new/dev.key";
        _repository.WriteFile(file, Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = State();

        Func<Task> write = operation switch
        {
            "merge" => () => OperationService.MergeAsync(Writer, context, current, "refs/heads/" + other, Timeout, Token),
            "rebase" => () => OperationService.RebaseAsync(Writer, context, current, "refs/heads/" + other, Timeout, Token),
            "cherry-pick" => () => OperationService.CherryPickAsync(Writer, context, current, _repository.Git("rev-parse", other), Timeout, Token),
            "revert" => () => OperationService.RevertAsync(Writer, context, current, _repository.Git("rev-parse", "removes"), Timeout, Token),
            _ => () => StashWriteService.ApplyAsync(Writer, context, _repository.Git("rev-parse", "stash@{0}"), pop: false, restoreIndex: false, Token),
        };
        (await Should.ThrowAsync<FilesInTheWayException>(write)).Paths.ShouldBe([file]);

        Read(file).ShouldBe(Mine);
        State().ShouldBe(before);
    }

    [Fact]
    public async Task HistoryEdit_ThatPutsAFileBeforeTheRenameOfItsDirectory_LooksForItInTheOldOne()
    {
        PrepareRenamedDirectory();
        _repository.Git("switch", "--quiet", "renames");
        var rename = Head();
        _repository.WriteFile("new/dev.key", "committed\n");
        _repository.Git("add", "--force", "new/dev.key");
        var add = _repository.Commit("Add a file");
        _repository.WriteFile("old/dev.key", Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var steps = new HistoryEditStep[] { new(add, HistoryEditAction.Keep, null), new(rename, HistoryEditAction.Keep, null) };

        var refused = await Should.ThrowAsync<FilesInTheWayException>(() =>
            HistoryEditService.EditAsync(Writer, _temp, context, new HistoryEdit("renames", add, steps, EvenIfPublished: false), Timeout, Token));

        refused.Paths.ShouldBe(["old/dev.key"]);
        Read("old/dev.key").ShouldBe(Mine);
        Head().ShouldBe(add);
    }

    [Fact]
    public async Task ContinueAsync_LooksAtEachCommitThatIsLeft_AlsoWhenTheyAreOfDifferentBranches()
    {
        PrepareRenamedDirectory();
        _repository.Git("switch", "--quiet", "--create", "conflicting", "main");
        _repository.WriteFile("a.txt", "conflicting\n").Commit("Conflict");
        _repository.Git("switch", "--quiet", "renames");
        _repository.WriteFile("a.txt", "renames\n").Commit("Change");
        _repository.TryGit("cherry-pick", "conflicting", "adds", "old").ExitCode.ShouldBe(1);
        _repository.WriteFile("a.txt", "resolved\n").WriteFile("new/dev.key", Mine);
        _repository.Git("commit", "--quiet", "--all", "--no-edit");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<FilesInTheWayException>(() => OperationSteps.ContinueAsync(Writer, context, Timeout, Token));

        refused.Paths.ShouldBe(["new/dev.key"]);
        Read("new/dev.key").ShouldBe(Mine);
    }

    [Fact]
    public async Task MergeAsync_IsNotStoppedByAFileOfTheSameNameInAnotherDirectory()
    {
        _repository.DeleteFile(".env");
        _repository.WriteFile("one/a.txt", "1\n").WriteFile("two/a.txt", "2\n").WriteFile("two/b.txt", "2\n").Commit("Directories");
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.WriteFile("two/settings.key", "committed\n");
        _repository.Git("add", "--force", "two/settings.key");
        _repository.Commit("Add settings");
        _repository.Git("switch", "--quiet", "main");
        _repository.DeleteFile("two/b.txt").WriteFile("one/b.txt", "1\n").Commit("Move a file");
        _repository.WriteFile("one/settings.key", Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await OperationService.MergeAsync(Writer, context, "main", "refs/heads/topic", Timeout, Token);

        Read("one/settings.key").ShouldBe(Mine);
        Read("two/settings.key").ShouldBe("committed\n");
    }

    /// <summary>Branch <c>adds</c> adds a file to the directory that <c>renames</c> renames; <c>removes</c> and a stash have it too.</summary>
    private void PrepareRenamedDirectory()
    {
        _repository.DeleteFile(".env");
        foreach (var number in Enumerable.Range(1, 3))
        {
            _repository.WriteFile($"old/{number}.txt", string.Concat(Enumerable.Range(number, 40).Select(line => $"{line}\n")));
        }

        _repository.Commit("Directory");
        _repository.Git("switch", "--quiet", "--create", "renames");
        _repository.Git("mv", "old", "new");
        _repository.Commit("Rename the directory");
        _repository.Git("switch", "--quiet", "--create", "renames-to-root", "main");
        _repository.Git("mv", "old/1.txt", "old/2.txt", "old/3.txt", ".");
        _repository.Commit("Move the files up");
        _repository.Git("switch", "--quiet", "--create", "adds", "main");
        _repository.WriteFile("old/dev.key", "committed\n");
        _repository.Git("add", "--force", "old/dev.key");
        _repository.Git("stash", "push", "--quiet");
        _repository.WriteFile("old/dev.key", "committed\n");
        _repository.Git("add", "--force", "old/dev.key");
        _repository.Commit("Add a file");
        _repository.Git("switch", "--quiet", "--create", "removes");
        _repository.Git("rm", "--quiet", "old/dev.key");
        _repository.Commit("Remove the file");
    }

    /// <summary>A cherry-pick that stopped, after which <c>.env</c> was taken out of the index; HEAD has it.</summary>
    private void StopWithoutTheFileInTheIndex(string ignored)
    {
        _repository.DeleteFile(".env");
        _repository.Git("switch", "--quiet", "old");
        _repository.WriteFile("a.txt", "old\n").Commit("Conflict");
        _repository.Git("switch", "--quiet", "--create", "picks", "changed");
        _repository.WriteFile("a.txt", "picks\n").Commit("Picks");
        _repository.TryGit("cherry-pick", "old").ExitCode.ShouldBe(1);
        _repository.Git("rm", "--quiet", "--cached", ".env");
        _repository.DeleteFile(".env").WriteFile(".git/info/exclude", ".env\n").WriteFile(ignored, Mine);
    }

    private Task LeaveAsync(string step, RepositoryContext context) => step == "abort"
        ? OperationSteps.AbortAsync(Writer, _backups.Store, context, withoutBackup: false, Token)
        : OperationSteps.SkipAsync(Writer, _backups.Store, context, withoutBackup: false, Timeout, Token);

    [Theory]
    [InlineData("abort")]
    [InlineData("skip")]
    public async Task AbortAndSkip_KeepACopyOfAnIgnoredFileTheyOverwrite(string step)
    {
        StopWithoutTheFileInTheIndex(".env");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        if (InstalledGit.Version < new GitVersion(2, 34, 0))
        {
            await Should.ThrowAsync<GitRefusedException>(() => LeaveAsync(step, context));
            Read(".env").ShouldBe(Mine);
            return;
        }

        await LeaveAsync(step, context);

        Read(".env").ShouldBe("changed\n");
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
        var kept = (await DiscardService.ListAsync(Writer, _backups.Store, context, Token)).ShouldHaveSingleItem();
        kept.Paths.ShouldContain(".env");
        await DiscardService.UndoAsync(Writer, _backups.Store, context, kept.BackupId, Token);
        Read(".env").ShouldBe(Mine);
    }

    [Theory]
    [InlineData("abort")]
    [InlineData("skip")]
    public async Task AbortAndSkip_AreRefusedWhenAnIgnoredFolderIsInPlaceOfAFile(string step)
    {
        StopWithoutTheFileInTheIndex(".env/mine.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<FilesInTheWayException>(() => LeaveAsync(step, context))).Paths.ShouldBe([".env"]);

        Read(".env/mine.txt").ShouldBe(Mine);
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBe(OperationInProgress.CherryPick);
        _backups.IsEmpty.ShouldBeTrue();
    }

    [Theory]
    [InlineData("cherry-pick")]
    [InlineData("revert")]
    [InlineData("rebase")]
    public async Task ContinueAsync_ChecksTheCommitsThatAreLeft(string operation)
    {
        _repository.DeleteFile(".env");
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.WriteFile("a.txt", "topic\n").Commit("Conflict");
        _repository.WriteFile("dev.key", "topic\n");
        _repository.Git("add", "--force", "dev.key");
        _repository.Commit("Add a key");
        _repository.Git("rm", "--quiet", "dev.key");
        _repository.Commit("Remove the key");
        _repository.WriteFile("a.txt", "topic again\n").Commit("Conflict again");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("a.txt", "main\n").Commit("Main");
        string[] command = operation switch
        {
            "cherry-pick" => ["cherry-pick", "topic~3", "topic~2"],
            "revert" => ["revert", "--no-edit", "topic", "topic~1"],
            _ => ["rebase", "main", "topic"],
        };
        _repository.TryGit(command).ExitCode.ShouldBe(1);
        _repository.WriteFile("a.txt", "resolved\n").WriteFile("dev.key", Mine);
        _repository.Git("add", "a.txt");
        if (operation != "rebase")
        {
            _repository.Git("commit", "--quiet", "--no-edit");
        }

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = State();

        var refused = await Should.ThrowAsync<FilesInTheWayException>(() => OperationSteps.ContinueAsync(Writer, context, Timeout, Token));

        refused.Paths.ShouldBe(["dev.key"]);
        Read("dev.key").ShouldBe(Mine);
        State().ShouldBe(before);
        (await StatusService.DetectOperationAsync(context, Token)).ShouldNotBeNull();
    }
}
