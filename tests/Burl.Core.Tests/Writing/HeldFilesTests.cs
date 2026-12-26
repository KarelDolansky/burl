using System.Runtime.InteropServices;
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

/// <summary>With one file that git cannot replace it leaves a write half done, or says that it is done; Burl does not start it.</summary>
public sealed class HeldFilesTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly SessionTempDirectory _temp = new();
    private readonly TestBackups _backups = new();
    private readonly string _stash;

    /// <summary><c>topic</c> changes <c>a.txt</c> and <c>changed/f.txt</c>, deletes <c>deleted/f.txt</c> and adds <c>z.txt</c>; <c>main</c> has another commit.</summary>
    public HeldFilesTests()
    {
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        foreach (var file in (string[])["a.txt", "changed/f.txt", "deleted/f.txt", "same/f.txt", "main.txt"])
        {
            _repository.WriteFile(file, "base\n");
        }

        _repository.Commit("Base");
        _repository.WriteFile("changed/f.txt", "stashed\n").DeleteFile("deleted/f.txt").WriteFile("a.txt", "stashed\n");
        _repository.Git("stash", "push", "--quiet");
        _stash = _repository.Git("rev-parse", "stash@{0}");
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.DeleteFile("deleted/f.txt");
        _repository.WriteFile("a.txt", "topic\n").WriteFile("changed/f.txt", "topic\n").WriteFile("z.txt", "topic\n").Commit("Topic");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("main.txt", "main\n").Commit("Main");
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

    private string State() => string.Join('\n', _repository.Git("status", "--porcelain=v2", "--branch", "--untracked-files=all"), _repository.Git("for-each-ref"));

    private string Commit(string revision) => _repository.Git("rev-parse", revision);

    private void Prepare(string operation)
    {
        switch (operation)
        {
            case "fast-forward":
                _repository.Git("switch", "--quiet", "--force-create", "main", "main~1");
                break;
            case "reset" or "revert":
                _repository.Git("switch", "--quiet", "--force-create", "main", "topic");
                break;
            case "history edit":
                _repository.Git("switch", "--quiet", "--force-create", "main", "topic");
                _repository.WriteFile("main.txt", "main\n").Commit("Last");
                break;
            case "abort" or "take a side":
                _repository.WriteFile("changed/f.txt", "main\n").DeleteFile("deleted/f.txt").WriteFile("deleted/f.txt", "main\n").Commit("Conflict");
                _repository.TryGit("merge", "--quiet", "topic").ExitCode.ShouldBe(1);
                break;
            case "discard":
                _repository.WriteFile("a.txt", "mine\n").WriteFile("changed/f.txt", "mine\n").WriteFile("deleted/f.txt", "mine\n");
                break;
        }
    }

    private Task DoAsync(string operation, RepositoryContext context) => operation switch
    {
        "switch" => BranchService.SwitchAsync(Writer, context, "topic", leftCommit: null, Token),
        "check out" => BranchService.DetachAsync(Writer, context, Commit("topic"), leftCommit: null, Token),
        "new branch" => BranchService.CreateAsync(Writer, context, "fresh", "refs/heads/topic", switchTo: true, leftCommit: null, Token),
        "reset" => ResetService.ResetAsync(Writer, context, "main", Commit("main"), Commit("main~1"), ResetMode.Drop, evenIfPublished: false, Token),
        "merge" or "fast-forward" => OperationService.MergeAsync(Writer, context, "main", "refs/heads/topic", Timeout, Token),
        "rebase" => OperationService.RebaseAsync(Writer, context, "main", "refs/heads/topic", Timeout, Token),
        "cherry-pick" => OperationService.CherryPickAsync(Writer, context, "main", Commit("topic"), Timeout, Token),
        "revert" => OperationService.RevertAsync(Writer, context, "main", Commit("topic"), Timeout, Token),
        "history edit" => HistoryEditService.EditAsync(Writer, _temp, context, new HistoryEdit("main", Commit("main"), [new(Commit("main"), HistoryEditAction.Keep, null), new(Commit("main~1"), HistoryEditAction.Keep, null)], EvenIfPublished: false), Timeout, Token),
        "apply" => StashWriteService.ApplyAsync(Writer, context, _stash, pop: false, restoreIndex: false, Token),
        "abort" => OperationSteps.AbortAsync(Writer, _backups.Store, context, withoutBackup: false, Token),
        "take a side" => OperationService.TakeSideAsync(Writer, _backups.Store, context, ["changed/f.txt", "deleted/f.txt"], ConflictSide.Incoming, withoutBackup: false, Token),
        "discard" => DiscardService.DiscardAsync(Writer, _backups.Store, context, ["a.txt", "changed/f.txt", "deleted/f.txt"], withoutBackup: false, Token),
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null),
    };

    public static MatrixTheoryData<string, string> Writes { get; } = new(
        ["switch", "check out", "new branch", "reset", "merge", "fast-forward", "rebase", "cherry-pick", "revert", "history edit", "apply", "abort", "take a side", "discard"],
        ["changed/f.txt", "deleted/f.txt"]);

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task Write_IsNotStartedWhileAnotherProgramHoldsAFile(string operation, string held)
    {
        Prepare(operation);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = State();
        var isNew = !File.Exists(_repository.FullPath(held));
        Assert.SkipWhen(isNew && OperatingSystem.IsWindows(), "Nobody holds a file that does not exist.");
        Directory.CreateDirectory(Path.GetDirectoryName(_repository.FullPath(held))!);

        using (HeldFile.Hold(_repository.FullPath(held)))
        {
            var refused = await Should.ThrowAsync<FilesHeldException>(() => DoAsync(operation, context));
            refused.Paths.ShouldBe([held]);
            refused.Message.ShouldBe($"Nothing was done: another program has '{held}' open, or the folder is protected against changes. Close the program, then try again.");
            State().ShouldBe(before);
        }

        await DoAsync(operation, context);
        State().ShouldNotBe(before);
    }

    [Theory]
    [InlineData("switch")]
    [InlineData("reset")]
    [InlineData("merge")]
    [InlineData("rebase")]
    [InlineData("apply")]
    [InlineData("abort")]
    [InlineData("discard")]
    public async Task Write_IsDoneWhenItLeavesTheHeldFileAlone(string operation)
    {
        Prepare(operation);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = State();

        using (HeldFile.Hold(_repository.FullPath("same/f.txt")))
        {
            await DoAsync(operation, context);
        }

        State().ShouldNotBe(before);
    }

    [Fact]
    public async Task Switch_IsNotStartedWhenTheUserMayNotDeleteAFile()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        using (HeldFile.Protect(_repository.FullPath("changed/f.txt")))
        {
            if (HeldFile.ProtectionIsIgnored())
            {
                await DoAsync("switch", context);
                Read("changed/f.txt").ShouldBe("topic\n");
            }
            else
            {
                await RefusesWhatGitCannotDoAsync(context);
            }
        }
    }

    [Fact]
    public async Task Switch_IsNotStartedWhileATrackedLibraryIsLoaded()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows keeps a loaded library.");
        File.Copy(Path.Combine(Environment.SystemDirectory, "version.dll"), _repository.FullPath("changed/f.txt"), overwrite: true);
        _repository.Commit("Library");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var library = NativeLibrary.Load(_repository.FullPath("changed/f.txt"));
        try
        {
            await RefusesWhatGitCannotDoAsync(context);
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }

    /// <summary>The name of a deleted file stays taken while it is open, except on Windows 11.</summary>
    [Theory]
    [InlineData(FileShare.ReadWrite | FileShare.Delete)]
    [InlineData(FileShare.Read | FileShare.Delete)]
    public async Task Switch_IsNotStartedWhileAProgramThatSharesTheDeletionHasAFileOpen(FileShare share)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Elsewhere an open file can be replaced.");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = State();

        using (new FileStream(_repository.FullPath("changed/f.txt"), FileMode.Open, FileAccess.Read, share))
        {
            (await Should.ThrowAsync<FilesHeldException>(() => DoAsync("switch", context))).Paths.ShouldBe(["changed/f.txt"]);
            State().ShouldBe(before);
        }

        await DoAsync("switch", context);
        Read("changed/f.txt").ShouldBe("topic\n");
    }

    [Fact]
    public async Task Switch_WaitsForAProgramThatHasAFileOpenForAMoment()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var scanner = new FileStream(_repository.FullPath("changed/f.txt"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var closed = Task.Delay(100, Token).ContinueWith(_ => scanner.Dispose(), Token, TaskContinuationOptions.None, TaskScheduler.Default);

        await DoAsync("switch", context);

        await closed;
        Read("changed/f.txt").ShouldBe("topic\n");
    }

    [Fact]
    public async Task Switch_ReplacesAReadOnlyFile()
    {
        var file = _repository.FullPath("changed/f.txt");
        File.SetAttributes(file, File.GetAttributes(file) | FileAttributes.ReadOnly);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await DoAsync("switch", context);

        Read("changed/f.txt").ShouldBe("topic\n");
    }

    private async Task RefusesWhatGitCannotDoAsync(RepositoryContext context)
    {
        var before = State();

        (await Should.ThrowAsync<FilesHeldException>(() => DoAsync("switch", context))).Paths.ShouldBe(["changed/f.txt"]);

        State().ShouldBe(before);
        _repository.TryGit("switch", "topic").StandardError.ShouldContain("unable to unlink old 'changed/f.txt'");
    }

    [Theory]
    [InlineData(@"C:\work\", @"\\?\C:\work\")]
    [InlineData(@"\\server\share\", @"\\?\UNC\server\share\")]
    [InlineData(@"\\?\C:\work\", @"\\?\C:\work\")]
    public void LongPath_GetsTheFormThatWindowsTakes(string directory, string expected)
    {
        var file = new string('x', 260);

        HeldFiles.Extended(directory + file).ShouldBe(expected + file);
        HeldFiles.Extended(directory + "x").ShouldBe(directory + "x");
    }

    [Fact]
    public async Task CherryPickAsync_SeesThatAHeldFileFollowsARename()
    {
        Directory.CreateDirectory(_repository.FullPath("renamed"));
        _repository.Git("mv", "changed/f.txt", "renamed/f.txt");
        _repository.Commit("Rename");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = State();

        using (HeldFile.Hold(_repository.FullPath("renamed/f.txt")))
        {
            (await Should.ThrowAsync<FilesHeldException>(() => DoAsync("cherry-pick", context))).Paths.ShouldBe(["renamed/f.txt"]);
        }

        State().ShouldBe(before);
    }

    [Fact]
    public async Task UndoAsync_PutsBackAllFilesOrNone()
    {
        Prepare("discard");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        await DoAsync("discard", context);
        var id = (await DiscardService.ListAsync(Writer, _backups.Store, context, Token)).ShouldHaveSingleItem().BackupId;

        using (HeldFile.Hold(_repository.FullPath("changed/f.txt")))
        {
            (await Should.ThrowAsync<FilesHeldException>(() => DiscardService.UndoAsync(Writer, _backups.Store, context, id, Token))).Paths.ShouldBe(["changed/f.txt"]);
            Read("a.txt").ShouldBe("base\n");
        }

        await DiscardService.UndoAsync(Writer, _backups.Store, context, id, Token);
        Read("a.txt").ShouldBe("mine\n");
        Read("changed/f.txt").ShouldBe("mine\n");
    }

    [Theory]
    [InlineData("merge with a stash")]
    [InlineData("rebase with a stash")]
    [InlineData("rebase of nothing with a stash")]
    public async Task AutomaticStash_IsNotMadeWhileAnotherProgramHoldsAChangedFile(string operation)
    {
        _repository.Git("config", operation.StartsWith("merge", StringComparison.Ordinal) ? "merge.autoStash" : "rebase.autoStash", "true");
        _repository.WriteFile("same/f.txt", "mine\n").WriteFile("main.txt", "mine\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = State();

        using (HeldFile.Hold(_repository.FullPath("same/f.txt")))
        {
            (await Should.ThrowAsync<FilesHeldException>(() => operation == "rebase of nothing with a stash"
                ? OperationService.RebaseAsync(Writer, context, "main", Commit("main~1"), Timeout, Token)
                : DoAsync(operation.Split(' ')[0], context))).Paths.ShouldBe(["same/f.txt"]);
        }

        State().ShouldBe(before);
        Read("main.txt").ShouldBe("mine\n");
    }

    /// <summary>git resets the working tree when it refuses a merge. With a file it cannot replace it then drops the changes of all others.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MergeThatGitWouldRefuse_IsNotStarted(bool isStaged)
    {
        _repository.WriteFile("same/f.txt", "mine\n").WriteFile("main.txt", "mine\n");
        if (isStaged)
        {
            _repository.WriteFile("new.txt", "mine\n");
            _repository.Git("add", "new.txt");
        }
        else
        {
            _repository.WriteFile("a.txt", "mine\n");
        }

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = State();

        using (HeldFile.Hold(_repository.FullPath("same/f.txt")))
        {
            var refused = await Should.ThrowAsync<LocalChangesInTheWayException>(() => DoAsync("merge", context));
            refused.Paths.ShouldBe([isStaged ? "new.txt" : "a.txt"]);
            refused.Message.ShouldBe(isStaged
                ? "Nothing was done: git merges only when nothing is staged. Commit, stash or unstage 'new.txt' first."
                : "Nothing was done: the merge changes 'a.txt', which has changes that are in no commit. Commit or stash them first.");
        }

        State().ShouldBe(before);
        Read("main.txt").ShouldBe("mine\n");
    }

    [Fact]
    public async Task MergeAsync_KeepsChangesOfAFileThatIsTheSameOnBothSides()
    {
        _repository.WriteFile("a.txt", "topic\n").Commit("Same change");
        _repository.WriteFile("a.txt", "mine\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await OperationService.MergeAsync(Writer, context, "main", "refs/heads/topic", Timeout, Token)).StoppedIn.ShouldBeNull();

        Read("a.txt").ShouldBe("mine\n");
        Read("z.txt").ShouldBe("topic\n");
    }

    [Theory]
    [InlineData("switch", true)]
    [InlineData("fast-forward", false)]
    public async Task FileThatIsHeldOnlyOnceGitRuns_IsReported(string operation, bool isDone)
    {
        Prepare(operation);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        FilesNotWrittenException failure;
        using (HeldFile.HoldOnceGitWrites(_repository, "a.txt", "changed/f.txt"))
        {
            failure = await Should.ThrowAsync<FilesNotWrittenException>(() => operation == "switch"
                ? BranchService.SwitchAsync(Writers.CreateTrusting(), context, "topic", leftCommit: null, Token)
                : OperationService.MergeAsync(Writers.CreateTrusting(), context, "main", "refs/heads/topic", Timeout, Token));
        }

        failure.IsDone.ShouldBe(isDone);
        failure.Output.ShouldContain("unable to unlink old 'changed/f.txt'");
        _repository.Git("branch", "--show-current").ShouldBe(operation == "switch" ? "topic" : "main");
        Read("changed/f.txt").ShouldBe("base\n");
    }
}
