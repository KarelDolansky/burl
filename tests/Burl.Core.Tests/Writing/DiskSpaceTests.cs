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
using NSubstitute;
using Shouldly;

namespace Burl.Core.Tests.Writing;

/// <summary>git stops in the middle of a write when the disk is full.</summary>
public sealed class DiskSpaceTests : IDisposable
{
    private const string Mine = "work, mine\n";
    private const int Large = 3 * 1024 * 1024;
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly TestBackups _backups = new(maxBytes: 64 * 1024 * 1024);
    private readonly IFreeSpace _freeSpace = Substitute.For<IFreeSpace>();

    /// <summary>The commits of <see cref="WriteOperations"/>, with a large <c>a.txt</c> in all of them.</summary>
    public DiskSpaceTests()
    {
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        Commit("first", "First");
        Commit("base", "Base");
        _repository.Git("switch", "--quiet", "--create", "topic");
        Commit("topic", "Topic");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("main.txt", "main\n").Commit("Main");
        _repository.WriteFile("work.txt", Mine);

        void Commit(string content, string message) =>
            _repository.WriteFile("a.txt", LargeContent(content)).WriteFile("work.txt", "work\n").Commit(message);
    }

    public void Dispose()
    {
        _backups.Dispose();
        _repository.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private RepositoryWriter Writer => Writers.CreateTrusting(freeSpace: _freeSpace);

    private static string LargeContent(string start) => start + "\n" + new string('x', Large) + "\n";

    private void SetFree(long bytes) => _freeSpace.Below(Arg.Any<string>()).Returns(bytes);

    private string State() => string.Join('\n', _repository.Git("status", "--porcelain=v2", "--branch"), _repository.Git("for-each-ref"), _repository.Git("stash", "list"));

    private string Read(string path) => File.ReadAllText(_repository.FullPath(path));

    private Task DoAsync(string operation, RepositoryContext context) => WriteOperations.RunAsync(operation, _repository, context, _backups, Writer);

    [Theory]
    [InlineData("switch")]
    [InlineData("detach")]
    [InlineData("create")]
    [InlineData("reset")]
    [InlineData("merge")]
    [InlineData("rebase")]
    [InlineData("cherry-pick")]
    [InlineData("revert")]
    [InlineData("discard")]
    [InlineData("stash")]
    public async Task Write_IsNotStartedWhenItsFilesDoNotFit(string operation)
    {
        WriteOperations.Prepare(operation, _repository);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = State();
        SetFree(DiskSpace.Reserve + Large);

        var failure = await Should.ThrowAsync<DiskFullException>(() => DoAsync(operation, context));

        failure.NeededBytes.ShouldBeGreaterThan(failure.FreeBytes);
        failure.Message.ShouldStartWith("Nothing was done: ");
        State().ShouldBe(before);
        Read("a.txt").ShouldStartWith("base\n");
        Read("work.txt").ShouldBe(operation == "rebase" ? "work\n" : Mine);
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
        _backups.IsEmpty.ShouldBeTrue();

        // The stash also makes an object of the changed file.
        SetFree(DiskSpace.Reserve + (operation == "stash" ? 3 : 2) * Large);
        await DoAsync(operation, context);
        Read("a.txt").ShouldNotStartWith("base\n");
    }

    [Fact]
    public async Task Write_GoesOnWhenTheFileSystemDoesNotTellWhatIsFree()
    {
        _freeSpace.Below(Arg.Any<string>()).Returns((long?)null);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await DoAsync("switch", context);

        Read("a.txt").ShouldStartWith("topic\n");
    }

    [Fact]
    public async Task Write_GoesOnWhenTheUserTurnedTheCheckOff()
    {
        SetFree(0);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await BranchService.SwitchAsync(Writers.CreateTrusting(new GitOptions { CheckFreeSpace = false }, _freeSpace), context, "topic", leftCommit: null, Token);

        Read("a.txt").ShouldStartWith("topic\n");
    }

    /// <summary>The changes are in the automatic stash, in the working tree while git writes the other files, and there again after it.</summary>
    [Theory]
    [InlineData("merge")]
    [InlineData("rebase")]
    public async Task Write_CountsTheChangesThatGitPutsAside(string operation)
    {
        Assert.SkipWhen(operation == "merge" && InstalledGit.Version < new GitVersion(2, 27, 0), "merge.autoStash came with git 2.27.");
        _repository.Git("config", $"{operation}.autoStash", "true");
        _repository.WriteFile("work.txt", LargeContent("mine"));
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = State();
        SetFree(DiskSpace.Reserve + (2 * Large) + (Large / 2));

        await Should.ThrowAsync<DiskFullException>(() => DoAsync(operation, context));

        State().ShouldBe(before);
        Read("work.txt").ShouldStartWith("mine\n");
        SetFree(DiskSpace.Reserve + (4 * Large));
        await DoAsync(operation, context);
        Read("work.txt").ShouldStartWith("mine\n");
        Read("a.txt").ShouldStartWith("topic\n");
    }

    [Fact]
    public async Task ApplyAsync_IsNotStartedWhenTheStashDoesNotFit()
    {
        _repository.WriteFile("a.txt", LargeContent("stashed"));
        _repository.Git("stash", "push", "--quiet");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = State();
        SetFree(DiskSpace.Reserve + Large);

        await Should.ThrowAsync<DiskFullException>(() =>
            StashWriteService.ApplyAsync(Writer, context, _repository.Git("rev-parse", "stash"), pop: true, restoreIndex: false, Token));

        State().ShouldBe(before);
        Read("a.txt").ShouldStartWith("base\n");
    }

    [Fact]
    public async Task UndoAsync_IsNotStartedWhenTheFilesDoNotFit()
    {
        _repository.WriteFile("a.txt", LargeContent("mine")).WriteFile("new.txt", "new\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        SetFree(long.MaxValue);
        var discarded = await DiscardService.DiscardAsync(Writer, _backups.Store, context, ["a.txt", "new.txt"], withoutBackup: false, Token);
        var before = State();
        SetFree(DiskSpace.Reserve + Large);

        await Should.ThrowAsync<DiskFullException>(UndoAsync);

        State().ShouldBe(before);
        Read("a.txt").ShouldStartWith("base\n");
        SetFree(DiskSpace.Reserve + (2 * Large));
        await UndoAsync();
        Read("a.txt").ShouldStartWith("mine\n");
        Read("new.txt").ShouldBe("new\n");
        _backups.IsEmpty.ShouldBeTrue();

        Task UndoAsync() => DiscardService.UndoAsync(Writer, _backups.Store, context, discarded.BackupId!, Token);
    }

    /// <summary>Stops a merge at a conflict in <c>a.txt</c>.</summary>
    private void Conflict()
    {
        _repository.Git("restore", "work.txt");
        _repository.WriteFile("a.txt", LargeContent("ours")).Commit("Ours");
        _repository.TryGit("merge", "topic").ExitCode.ShouldBe(1);
    }

    /// <summary>The copies for the undo may take the space that git needs.</summary>
    [Fact]
    public async Task AbortAsync_LooksAgainAfterItCopiedTheFiles()
    {
        Conflict();
        var conflict = Read("a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = State();
        _freeSpace.Below(Arg.Any<string>()).Returns(_ => _backups.IsEmpty ? long.MaxValue : DiskSpace.Reserve + Large);

        await Should.ThrowAsync<DiskFullException>(AbortAsync);

        State().ShouldBe(before);
        Read("a.txt").ShouldBe(conflict);
        _backups.IsEmpty.ShouldBeTrue();
        SetFree(long.MaxValue);
        await AbortAsync();
        Read("a.txt").ShouldStartWith("ours\n");

        Task AbortAsync() => OperationService.AbortAsync(Writer, _backups.Store, context, withoutBackup: false, Token);
    }

    [Theory]
    [InlineData(ConflictSide.Head)]
    [InlineData(ConflictSide.Incoming)]
    public async Task TakeSideAsync_IsNotStartedWhenTheVersionDoesNotFit(ConflictSide side)
    {
        Conflict();
        var conflict = Read("a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        SetFree(DiskSpace.Reserve + Large);

        await Should.ThrowAsync<DiskFullException>(TakeAsync);

        Read("a.txt").ShouldBe(conflict);
        SetFree(DiskSpace.Reserve + (2 * Large));
        await TakeAsync();
        Read("a.txt").ShouldStartWith(side == ConflictSide.Head ? "ours\n" : "topic\n");

        Task TakeAsync() => OperationService.TakeSideAsync(Writer, _backups.Store, context, ["a.txt"], side, withoutBackup: false, Token);
    }
}
