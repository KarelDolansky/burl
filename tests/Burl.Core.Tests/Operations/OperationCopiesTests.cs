using Burl.Core.Git;
using Burl.Core.Operations;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.Operations;

/// <summary>What Skip, Abort and taking one side replace can be restored.</summary>
public sealed class OperationCopiesTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly TestBackups _backups = new();

    public OperationCopiesTests()
    {
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        _repository.WriteFile("a.txt", "a\n").WriteFile("b.txt", "b\n").WriteFile("c.txt", "c\n").WriteFile("d.txt", "1\n2\n3\n4\n5\n6\n7\n8\n9\n");
        _repository.Commit("Base");
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.WriteFile("a.txt", "topic\n").WriteFile("c.txt", "topic\n").WriteFile("d.txt", "1\n2\n3\n4\n5\n6\n7\n8\ntopic\n").WriteFile("new.txt", "new\n");
        _repository.Commit("Topic");
        _repository.WriteFile("later.txt", "later\n");
        _repository.Commit("Later");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("a.txt", "main\n").WriteFile("d.txt", "main\n2\n3\n4\n5\n6\n7\n8\n9\n");
        _repository.Commit("Main");
    }

    public void Dispose()
    {
        _backups.Dispose();
        _repository.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RepositoryWriter Writer => Writers.Create();

    private Task AbortAsync(RepositoryContext context) => OperationSteps.AbortAsync(Writer, _backups.Store, context, withoutBackup: false, Token);

    private Task<IReadOnlyList<UndoableDiscard>> KeptAsync(RepositoryContext context) => DiscardService.ListAsync(Writer, _backups.Store, context, Token);

    private Task RestoreAsync(RepositoryContext context, UndoableDiscard kept) => DiscardService.UndoAsync(Writer, _backups.Store, context, kept.BackupId, Token);

    private string Read(string path) => File.ReadAllText(_repository.FullPath(path));

    /// <summary>A rebase of topic that stopped at its first commit: a.txt conflicts, c.txt and new.txt are staged as in the commit, d.txt is merged from both.</summary>
    private void StopARebase()
    {
        _repository.Git("switch", "--quiet", "topic");
        _repository.TryGit("rebase", "main").ExitCode.ShouldBe(1);
        _repository.Git("status", "--porcelain").ShouldBe("UU a.txt\nM  c.txt\nM  d.txt\nA  new.txt");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AbortAsync_OfARebase_KeepsResolutionsAndOtherChanges(bool staged)
    {
        StopARebase();
        _repository.WriteFile("a.txt", "resolved\n").WriteFile("b.txt", "mine\n").WriteFile("c.txt", "topic and mine\n");
        if (staged)
        {
            _repository.Git("add", "a.txt", "b.txt", "c.txt");
        }

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await AbortAsync(context);

        Read("a.txt").ShouldBe("topic\n");
        Read("b.txt").ShouldBe("b\n");
        _repository.Git("status", "--porcelain").ShouldBeEmpty();
        var kept = (await KeptAsync(context)).ShouldHaveSingleItem();
        kept.Cause.ShouldBe(DiscardCause.Abort);
        kept.Paths.ShouldBe(["a.txt", "b.txt", "c.txt", "d.txt"], ignoreOrder: true);

        await RestoreAsync(context, kept);

        Read("a.txt").ShouldBe("resolved\n");
        Read("b.txt").ShouldBe("mine\n");
        Read("c.txt").ShouldBe("topic and mine\n");
        Read("d.txt").ShouldBe("main\n2\n3\n4\n5\n6\n7\n8\ntopic\n");
        _backups.IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public async Task SkipAsync_OfARebase_KeepsTheResolutionAndOtherChanges()
    {
        StopARebase();
        _repository.WriteFile("a.txt", "resolved\n").WriteFile("b.txt", "mine\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var outcome = await OperationSteps.SkipAsync(Writer, _backups.Store, context, withoutBackup: false, Timeout, Token);

        outcome.StoppedIn.ShouldBeNull();
        Read("a.txt").ShouldBe("main\n");
        Read("b.txt").ShouldBe("b\n");
        Read("later.txt").ShouldBe("later\n");
        var kept = (await KeptAsync(context)).ShouldHaveSingleItem();
        kept.Cause.ShouldBe(DiscardCause.SkipCommit);
        kept.Paths.ShouldBe(["a.txt", "b.txt", "d.txt"], ignoreOrder: true);

        await RestoreAsync(context, kept);

        Read("a.txt").ShouldBe("resolved\n");
        Read("b.txt").ShouldBe("mine\n");
    }

    [Theory]
    [InlineData("merge")]
    [InlineData("cherry-pick")]
    public async Task AbortAsync_OfAMergeOrCherryPick_KeepsOnlyWhatGitReplaced(string command)
    {
        _repository.TryGit(command, command == "merge" ? "topic" : "topic~1").ExitCode.ShouldBe(1);
        _repository.WriteFile("a.txt", "resolved\n").WriteFile("b.txt", "mine\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await AbortAsync(context);

        Read("a.txt").ShouldBe("main\n");
        Read("b.txt").ShouldBe("mine\n");
        (await KeptAsync(context)).ShouldHaveSingleItem().Paths.ShouldBe(["a.txt", "d.txt"], ignoreOrder: true);
    }

    [Fact]
    public async Task AbortAsync_OfARevertOfTheFirstCommit_KeepsTheResolution()
    {
        _repository.TryGit("revert", "--no-edit", _repository.Git("rev-list", "--max-parents=0", "HEAD")).ExitCode.ShouldBe(1);
        _repository.Git("status", "--porcelain").ShouldBe("UD a.txt\nD  b.txt\nD  c.txt\nUD d.txt");
        _repository.WriteFile("a.txt", "resolved\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await AbortAsync(context);

        Read("a.txt").ShouldBe("main\n");
        var kept = (await KeptAsync(context)).ShouldHaveSingleItem();
        await RestoreAsync(context, kept);
        Read("a.txt").ShouldBe("resolved\n");
    }

    private void Stop(string operation)
    {
        if (operation == "rebase")
        {
            StopARebase();
            return;
        }

        _repository.TryGit(operation, operation == "merge" ? "topic" : "topic~1").ExitCode.ShouldBe(1);
    }

    private Task GiveUpAsync(string step, RepositoryContext context) => step == "abort"
        ? AbortAsync(context)
        : OperationSteps.SkipAsync(Writer, _backups.Store, context, withoutBackup: false, Timeout, Token);

    [Theory]
    [InlineData("rebase", "abort", true)]
    [InlineData("rebase", "abort", false)]
    [InlineData("rebase", "skip", true)]
    [InlineData("cherry-pick", "abort", true)]
    [InlineData("cherry-pick", "skip", false)]
    [InlineData("merge", "abort", true)]
    [InlineData("merge", "abort", false)]
    public async Task GivingUp_IsRefusedWhileOnlyTheIndexHasWhatTheUserStaged(string operation, string step, bool getsItBack)
    {
        Stop(operation);
        _repository.WriteFile("b.txt", "mine\n").Git("add", "b.txt");
        _repository.DeleteFile("b.txt");
        var before = _repository.Git("status", "--porcelain");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<FilesInTheWayException>(() => GiveUpAsync(step, context));

        refused.Paths.ShouldBe(["b.txt"]);
        refused.Kind.ShouldBe(InTheWay.DeletedSinceStaged);
        _repository.Git("status", "--porcelain").ShouldBe(before);
        (await StatusService.DetectOperationAsync(context, Token)).ShouldNotBeNull();
        _backups.IsEmpty.ShouldBeTrue();

        if (getsItBack)
        {
            await DiscardService.DiscardAsync(Writer, _backups.Store, context, ["b.txt"], withoutBackup: false, Token);
            Read("b.txt").ShouldBe("mine\n");
        }
        else
        {
            await StagingService.StageAsync(Writer, context, ["b.txt"], Token);
        }

        await GiveUpAsync(step, context);

        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
        Read("b.txt").ShouldBe("b\n");
        (await KeptAsync(context)).Any(kept => kept.Paths.Contains("b.txt")).ShouldBe(getsItBack);
    }

    [Theory]
    [InlineData("rebase", "abort", "assume-unchanged")]
    [InlineData("cherry-pick", "abort", "skip-worktree")]
    [InlineData("cherry-pick", "skip", "assume-unchanged")]
    [InlineData("merge", "abort", "skip-worktree")]
    public async Task GivingUp_IsRefusedWhileOnlyTheIndexHasWhatTheUserStagedAndGitDoesNotShowIt(string operation, string step, string mark)
    {
        Stop(operation);
        _repository.WriteFile("b.txt", "mine\n").Git("add", "b.txt");
        _repository.Git("update-index", "--" + mark, "b.txt");
        _repository.DeleteFile("b.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<FilesInTheWayException>(() => GiveUpAsync(step, context));

        refused.Paths.ShouldBe(["b.txt"]);
        refused.Kind.ShouldBe(InTheWay.StagedAndMarked);
        _repository.Git("show", ":b.txt").ShouldBe("mine");

        // As the message says.
        _repository.Git("update-index", "--no-" + mark, "b.txt");
        (await Should.ThrowAsync<FilesInTheWayException>(() => GiveUpAsync(step, context))).Kind.ShouldBe(InTheWay.DeletedSinceStaged);
        await StagingService.StageAsync(Writer, context, ["b.txt"], Token);
        await GiveUpAsync(step, context);

        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
        Read("b.txt").ShouldBe("b\n");
    }

    /// <summary>git itself stages a merged file outside of the sparse checkout without writing it.</summary>
    [Fact]
    public async Task GivingUp_IsNotRefusedForFilesOutsideOfASparseCheckout()
    {
        var lines = Enumerable.Range(1, 9).Select(line => $"line {line}").ToList();
        _repository.WriteFile("out/file.txt", string.Join('\n', lines) + "\n").Commit("Folder");
        _repository.Git("switch", "--quiet", "--create", "sparse");
        _repository.WriteFile("out/file.txt", string.Join('\n', [.. lines, "theirs"]) + "\n").WriteFile("a.txt", "theirs\n").Commit("Theirs");
        _repository.Git("switch", "--quiet", "-");
        _repository.WriteFile("out/file.txt", string.Join('\n', ["ours", .. lines]) + "\n").WriteFile("a.txt", "ours\n").Commit("Ours");
        _repository.Git("sparse-checkout", "init", "--cone");
        File.Exists(_repository.FullPath("out/file.txt")).ShouldBeFalse();
        _repository.TryGit("merge", "sparse").ExitCode.ShouldBe(1);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await GiveUpAsync("abort", context);

        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
        Read("a.txt").ShouldBe("ours\n");
    }

    [Theory]
    [InlineData("rebase", "abort")]
    [InlineData("cherry-pick", "skip")]
    [InlineData("merge", "abort")]
    public async Task GivingUp_IsNotRefusedForDeletedFilesThatTheAppliedCommitHas(string operation, string step)
    {
        Stop(operation);
        _repository.DeleteFile("c.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await GiveUpAsync(step, context);

        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
        Read("c.txt").ShouldBe(operation == "rebase" ? "topic\n" : "c\n");
    }

    [Fact]
    public async Task AbortAsync_DoesNotReportAFileThatIsAnEmptyFolderNow()
    {
        _repository.Git("switch", "--quiet", "topic");
        _repository.DeleteFile("b.txt");
        _repository.WriteFile("b.txt/inside.txt", "inside\n").Commit("A folder in place of a file");
        _repository.TryGit("rebase", "main").ExitCode.ShouldBe(1);
        _repository.DeleteFile("b.txt");
        Directory.CreateDirectory(_repository.FullPath("b.txt"));
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await AbortAsync(context);

        Read("b.txt/inside.txt").ShouldBe("inside\n");
        _repository.Git("status", "--porcelain").ShouldBeEmpty();
    }

    [Fact]
    public async Task AbortAsync_ThatFailsLeavesTheFilesAndNoCopy()
    {
        StopARebase();
        _repository.WriteFile("a.txt", "resolved\n");
        await File.WriteAllTextAsync(Path.Combine(_repository.GitDirectory, "index.lock"), "", Token);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<RepositoryLockedException>(() => AbortAsync(context));

        Read("a.txt").ShouldBe("resolved\n");
        _backups.IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public async Task FilesTooLargeToCopyAreReplacedOnlyWhenTheUserAgrees()
    {
        StopARebase();
        _repository.WriteFile("a.txt", new string('x', 100) + "\n");
        var backups = _backups.Create(maxBytes: 50);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<DiscardBackupTooLargeException>(() =>
            OperationService.TakeSideAsync(Writer, backups, context, ["a.txt"], ConflictSide.Incoming, withoutBackup: false, Token));
        await Should.ThrowAsync<DiscardBackupTooLargeException>(() =>
            OperationSteps.SkipAsync(Writer, backups, context, withoutBackup: false, Timeout, Token));
        await Should.ThrowAsync<DiscardBackupTooLargeException>(() =>
            OperationSteps.AbortAsync(Writer, backups, context, withoutBackup: false, Token));

        Read("a.txt").Length.ShouldBe(101);
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBe(OperationInProgress.Rebase);

        await OperationSteps.AbortAsync(Writer, backups, context, withoutBackup: true, Token);

        Read("a.txt").ShouldBe("topic\n");
        _backups.IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public async Task AFileWrittenWhileItIsCopiedStopsTheAbort()
    {
        StopARebase();
        _repository.WriteFile("a.txt", "resolved\n");
        var backups = _backups.Create(time: new WritingTimeProvider(() => _repository.WriteFile("a.txt", "written meanwhile\n")));
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var changed = await Should.ThrowAsync<DiscardFilesChangedException>(() =>
            OperationSteps.AbortAsync(Writer, backups, context, withoutBackup: false, Token));

        changed.Paths.ShouldBe(["a.txt"]);
        Read("a.txt").ShouldBe("written meanwhile\n");
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBe(OperationInProgress.Rebase);
        _backups.IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public async Task TakeSideAsync_CanBeUndone()
    {
        _repository.TryGit("merge", "topic").ExitCode.ShouldBe(1);
        _repository.WriteFile("a.txt", "resolved\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var taken = await OperationService.TakeSideAsync(Writer, _backups.Store, context, ["a.txt"], ConflictSide.Head, withoutBackup: false, Token);

        Read("a.txt").ShouldBe("main\n");
        taken.Paths.ShouldBe(["a.txt"]);
        var kept = (await KeptAsync(context)).ShouldHaveSingleItem();
        kept.ShouldSatisfyAllConditions(k => k.BackupId.ShouldBe(taken.BackupId), k => k.Cause.ShouldBe(DiscardCause.TakeSide));

        await RestoreAsync(context, kept);

        Read("a.txt").ShouldBe("resolved\n");
        _repository.Git("status", "--porcelain", "a.txt").ShouldBe("UU a.txt");
    }

    [Fact]
    public async Task TakeSideAsync_OfASideWithoutTheFile_CanBeUndone()
    {
        _repository.Git("switch", "--quiet", "topic");
        _repository.Git("rm", "--quiet", "a.txt");
        _repository.Commit("Remove a file");
        _repository.Git("switch", "--quiet", "main");
        _repository.TryGit("merge", "topic").ExitCode.ShouldBe(1);
        _repository.WriteFile("a.txt", "resolved\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await OperationService.TakeSideAsync(Writer, _backups.Store, context, ["a.txt"], ConflictSide.Incoming, withoutBackup: false, Token);

        File.Exists(_repository.FullPath("a.txt")).ShouldBeFalse();
        await RestoreAsync(context, (await KeptAsync(context)).ShouldHaveSingleItem());
        Read("a.txt").ShouldBe("resolved\n");
    }
}
