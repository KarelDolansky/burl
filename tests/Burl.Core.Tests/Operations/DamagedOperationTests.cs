using Burl.Core.Committing;
using Burl.Core.Operations;
using Burl.Core.Repositories;
using Burl.Core.Stashes;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;
using CommitService = Burl.Core.Committing.CommitService;

namespace Burl.Core.Tests.Operations;

/// <summary>After a power failure the files in which git keeps the state of an operation in progress are empty.</summary>
public sealed class DamagedOperationTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly RepositoryWriter _writer = Writers.CreateTrusting();
    private readonly TestBackups _backups = new();

    public DamagedOperationTests()
    {
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        _repository.Git("config", "merge.autoStash", "true");
        _repository.Git("config", "rebase.autoStash", "true");
        _repository.WriteFile("a.txt", "base\n").WriteFile("b.txt", "base\n").Commit("Base");
        _repository.Git("switch", "-c", "side");
        _repository.WriteFile("a.txt", "side\n").Commit("Side 1");
        _repository.WriteFile("c.txt", "c\n").Commit("Side 2");
        _repository.WriteFile("d.txt", "d\n").Commit("Side 3");
        _repository.Git("switch", "main");
        _repository.WriteFile("a.txt", "main\n").Commit("Main");
    }

    public static TheoryData<string[], string, bool> StateOfRebase => new()
    {
        { [], "rebase-merge/git-rebase-todo", true },
        { [], "rebase-merge/head-name", true },
        { [], "rebase-merge/orig-head", false },
        { [], "rebase-merge/onto", false },
        { [], "rebase-merge/autostash", false },
        { ["--apply"], "rebase-apply/next", true },
        { ["--apply"], "rebase-apply/last", true },
        { ["--apply"], "rebase-apply/head-name", true },
        { ["--apply"], "rebase-apply/orig-head", false },
        { ["--apply"], "rebase-apply/autostash", false },
    };

    public void Dispose()
    {
        _backups.Dispose();
        _repository.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Task<RepositoryContext> OpenAsync() => Infrastructure.Repositories.OpenAsync(_repository.Path);

    private Task<OperationOutcome> ContinueAsync(RepositoryContext context) => OperationService.ContinueAsync(_writer, context, stoppedAt: null, Timeout, Token);

    private Task<OperationOutcome> SkipAsync(RepositoryContext context) =>
        OperationService.SkipAsync(_writer, _backups.Store, context, stoppedAt: null, withoutBackup: false, Timeout, Token);

    private Task AbortAsync(RepositoryContext context) => OperationService.AbortAsync(_writer, _backups.Store, context, withoutBackup: false, Token);

    private Task<CommitResult> CommitAsync(RepositoryContext context) => CommitService.CommitAsync(_writer, context, "Done", amends: null, Timeout, Token);

    private void Damage(string file, bool isEmpty)
    {
        var path = Path.Combine(_repository.GitDirectory, file);
        File.WriteAllBytes(path, isEmpty ? [] : new byte[File.ReadAllBytes(path).Length]);
    }

    private void Start(params string[] command)
    {
        _repository.TryGit(command).ExitCode.ShouldNotBe(0);
        _repository.WriteFile("a.txt", "resolved\n").Git("add", "a.txt");
    }

    private string Subjects(string revision) => _repository.Git("log", "--format=%s", revision).ReplaceLineEndings(",");

    private async Task EnsureRefusedAsync(Func<Task> step, string file)
    {
        var before = Snapshot();

        var refused = await Should.ThrowAsync<OperationDamagedException>(step);

        refused.File.ShouldBe(file);
        refused.Message.ShouldContain(file);
        Snapshot().ShouldBe(before);
    }

    private string Snapshot() => string.Join('\n', _repository.Git("status", "--porcelain=v2"), _repository.Git("for-each-ref"), _repository.Git("rev-parse", "HEAD"), File.ReadAllText(_repository.FullPath("a.txt")));

    [Theory]
    [MemberData(nameof(StateOfRebase))]
    public async Task ARebase_DoesNotGoOnWithADamagedFile(string[] options, string file, bool canAbort)
    {
        foreach (var isEmpty in (bool[])[true, false])
        {
            _repository.Git("switch", "side");
            _repository.WriteFile("b.txt", "mine\n");
            Start(["rebase", .. options, "main"]);
            await using var context = await OpenAsync();
            Damage(file, isEmpty);

            await EnsureRefusedAsync(() => ContinueAsync(context), file);
            await EnsureRefusedAsync(() => SkipAsync(context), file);
            if (canAbort)
            {
                await AbortAsync(context);
                Subjects("HEAD").ShouldBe("Side 3,Side 2,Side 1,Base");
                File.ReadAllText(_repository.FullPath("b.txt")).ShouldBe("mine\n");
            }
            else
            {
                await EnsureRefusedAsync(() => AbortAsync(context), file);
                _repository.Git("rebase", "--quit");
                _repository.Git("reset", "--hard");
            }

            Subjects("side").ShouldBe("Side 3,Side 2,Side 1,Base");
            _repository.Git("switch", "--force", "side");
            _repository.Git("reset", "--hard");
        }
    }

    [Theory]
    [InlineData]
    [InlineData("--apply")]
    public async Task ARebase_GoesOnWhenItsStateIsWhole(params string[] options)
    {
        _repository.Git("switch", "side");
        _repository.WriteFile("b.txt", "mine\n");
        Start(["rebase", .. options, "main"]);
        await using var context = await OpenAsync();

        (await ContinueAsync(context)).StoppedIn.ShouldBeNull();

        Subjects("side").ShouldBe("Side 3,Side 2,Side 1,Main,Base");
        File.ReadAllText(_repository.FullPath("b.txt")).ShouldBe("mine\n");
    }

    [Theory]
    [InlineData]
    [InlineData("--apply")]
    public async Task ARebase_ThatStoppedAtItsLastCommitGoesOn(params string[] options)
    {
        _repository.Git("switch", "--detach", "side~2");
        Start(["rebase", .. options, "main"]);
        await using var context = await OpenAsync();

        (await ContinueAsync(context)).StoppedIn.ShouldBeNull();

        Subjects("HEAD").ShouldBe("Side 1,Main,Base");
    }

    [Theory]
    [InlineData("msgnum")]
    [InlineData("end")]
    public async Task ARebaseAtItsLastCommit_DoesNotGoOnWithoutItsNumbers(string file)
    {
        _repository.Git("switch", "--detach", "side~2");
        Start("rebase", "main");
        await using var context = await OpenAsync();
        Damage("rebase-merge/" + file, isEmpty: true);

        await EnsureRefusedAsync(() => ContinueAsync(context), "rebase-merge/git-rebase-todo");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AMerge_IsNotCommittedWithoutTheMergedCommit(bool isEmpty)
    {
        _repository.WriteFile("b.txt", "mine\n");
        Start("merge", "side");
        await using var context = await OpenAsync();
        Damage(OperationHead.Merge, isEmpty);

        (await OperationDetails.ReadAsync(context, Token)).Incoming.ShouldBeNull();
        await EnsureRefusedAsync(() => CommitAsync(context), OperationHead.Merge);
        await Should.ThrowAsync<OperationNotStashableException>(() => StashWriteService.PushAsync(_writer, context, message: null, includeUntracked: false, Token));

        await AbortAsync(context);

        Subjects("HEAD").ShouldBe("Main,Base");
        File.ReadAllText(_repository.FullPath("b.txt")).ShouldBe("mine\n");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AMerge_DoesNotEndWithoutTheChangesThatWerePutAside(bool isEmpty)
    {
        Assert.SkipUnless(_repository.HasRefFiles, "The refs are not in files.");
        _repository.WriteFile("b.txt", "mine\n");
        Start("merge", "side");
        await using var context = await OpenAsync();
        Damage(OperationHead.MergeAutoStash, isEmpty);

        await EnsureRefusedAsync(() => CommitAsync(context), OperationHead.MergeAutoStash);
        await EnsureRefusedAsync(() => AbortAsync(context), OperationHead.MergeAutoStash);
    }

    [Theory]
    [InlineData("cherry-pick", OperationHead.CherryPick, true)]
    [InlineData("cherry-pick", OperationHead.CherryPick, false)]
    [InlineData("revert", OperationHead.Revert, true)]
    [InlineData("revert", OperationHead.Revert, false)]
    public async Task APickedCommit_IsNotCommittedWithoutItsName(string command, string head, bool isEmpty)
    {
        Assert.SkipUnless(_repository.HasRefFiles, "The refs are not in files.");
        Start(command, "--no-edit", "side~2");
        await using var context = await OpenAsync();
        Damage(head, isEmpty);

        await EnsureRefusedAsync(() => CommitAsync(context), head);
        await EnsureRefusedAsync(() => ContinueAsync(context), head);
        await EnsureRefusedAsync(() => AbortAsync(context), head);

        File.Delete(Path.Combine(_repository.GitDirectory, head));
        await CommitAsync(context);
        (await StatusService.GetStatusAsync(context, Token)).Operation.ShouldBeNull();
    }
}
