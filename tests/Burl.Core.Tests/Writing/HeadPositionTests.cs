using Burl.Core.Branches;
using Burl.Core.Committing;
using Burl.Core.Git;
using Burl.Core.Operations;
using Burl.Core.Repositories;
using Burl.Core.Stashes;
using Burl.Core.Storage;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.Writing;

/// <summary>Another program moves HEAD after a write has looked at it and before git starts.</summary>
public sealed class HeadPositionTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly SessionTempDirectory _temp = new();
    private readonly string _first;
    private readonly string _second;
    private readonly string _other;

    public HeadPositionTests()
    {
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        _first = _repository.WriteFile("a.txt", "a\n").Commit("First");
        _repository.Git("switch", "--quiet", "--create", "other");
        _other = _repository.WriteFile("other.txt", "other\n").Commit("Other");
        _repository.Git("switch", "--quiet", "main");
        _second = _repository.WriteFile("b.txt", "b\n").Commit("Second");
        _repository.Git("branch", "topic");
    }

    public void Dispose()
    {
        _temp.Dispose();
        _repository.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("merge")]
    [InlineData("rebase")]
    [InlineData("cherry-pick")]
    [InlineData("revert")]
    [InlineData("reset")]
    [InlineData("reset --soft")]
    [InlineData("undo")]
    [InlineData("commit")]
    [InlineData("amend")]
    [InlineData("edit")]
    [InlineData("switch")]
    [InlineData("detach")]
    [InlineData("create")]
    [InlineData("stash")]
    public async Task AWriteMeantForTheBranch_LeavesAnotherOneAlone(string write)
    {
        if (write is "commit" or "amend" or "stash")
        {
            _repository.WriteFile("new.txt", "new\n").Git("add", "new.txt");
        }

        var status = _repository.Git("status", "--porcelain");
        using var runner = RunnerWithMeanwhile(IsLookAtHead, () => _repository.Git("switch", "--quiet", "topic"));
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var changed = await Should.ThrowAsync<BranchChangedException>(() => WriteAsync(write, Writers.CreateTrusting(runner: runner), context));

        changed.Message.ShouldBe("Nothing was done: it was meant for the branch 'main', but 'topic' is checked out now.");
        _repository.Git("rev-parse", "main", "topic").Split('\n').ShouldBe([_second, _second]);
        _repository.Git("symbolic-ref", "HEAD").ShouldBe("refs/heads/topic");
        _repository.Git("status", "--porcelain").ShouldBe(status);
        _repository.Git("stash", "list").ShouldBeEmpty();
    }

    [Fact]
    public async Task AWriteThatLookedAtAnEarlierCommitOfTheBranch_IsRefused()
    {
        var meanwhile = string.Empty;
        using var runner = RunnerWithMeanwhile(IsLookAtHead, () => meanwhile = _repository.WriteFile("c.txt", "c\n").Commit("Meanwhile"));
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<HeadMovedException>(() => WriteAsync("merge", Writers.CreateTrusting(runner: runner), context));

        _repository.Git("rev-parse", "main").ShouldBe(meanwhile);
        _repository.Git("status", "--porcelain").ShouldBeEmpty();
    }

    /// <summary>git releases the index before it moves HEAD, so the end of the wait for the index is too early to look.</summary>
    [Theory]
    [InlineData("undo", "log")]
    [InlineData("reset", "diff")]
    public async Task AWriteThatWaitsForASwitchInATerminal_IsRefused(string write, string lastLook)
    {
        var options = new GitOptions { IndexLockWait = TimeSpan.FromMinutes(1) };
        var index = Path.Combine(_repository.GitDirectory, "index");
        var indexLock = index + ".lock";
        Task? switching = null;
        using var runner = RunnerWithMeanwhile(
            request => request.Subcommand == lastLook,
            () =>
            {
                File.WriteAllBytes(indexLock, File.ReadAllBytes(index));
                switching = SwitchAsync();
            },
            options);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<BranchChangedException>(() => WriteAsync(write, Writers.CreateTrusting(options, runner: runner), context));

        await switching.ShouldNotBeNull();
        _repository.Git("rev-parse", "main", "topic").Split('\n').ShouldBe([_second, _second]);

        async Task SwitchAsync()
        {
            await Task.Delay(300, Token);
            File.Move(indexLock, index, overwrite: true);
            await Task.Delay(10, Token);
            _repository.Git("symbolic-ref", "HEAD", "refs/heads/topic");
        }
    }

    /// <summary>A commit names no branch, so it must not go to the one that is checked out when the wait ends.</summary>
    [Theory]
    [InlineData("merge")]
    [InlineData("undo")]
    [InlineData("commit")]
    [InlineData("amend")]
    [InlineData("detach")]
    [InlineData("stash")]
    public async Task AWriteAskedForDuringASwitchInATerminal_IsRefused(string write)
    {
        _repository.WriteFile("new.txt", "new\n").Git("add", "new.txt");
        var options = new GitOptions { IndexLockWait = TimeSpan.FromMinutes(1) };
        var index = Path.Combine(_repository.GitDirectory, "index");
        var indexLock = index + ".lock";
        await File.WriteAllBytesAsync(indexLock, await File.ReadAllBytesAsync(index, Token), Token);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var writing = WriteAsync(write, Writers.CreateTrusting(options), context);
        await Task.Delay(300, Token);
        File.Move(indexLock, index, overwrite: true);
        await Task.Delay(10, Token);
        _repository.Git("symbolic-ref", "HEAD", "refs/heads/topic");

        await Should.ThrowAsync<BranchChangedException>(() => writing);
        _repository.Git("rev-parse", "main", "topic").Split('\n').ShouldBe([_second, _second]);
        _repository.Git("stash", "list").ShouldBeEmpty();
    }

    [Theory]
    [InlineData("undo", "log")]
    [InlineData("reset", "diff")]
    public async Task AWriteBetweenTheStepsOfASwitchInATerminal_IsRefused(string write, string lastLook)
    {
        var options = new GitOptions { IndexLockWait = TimeSpan.FromMinutes(1), IndexQuietTime = TimeSpan.FromSeconds(1) };
        Task? switching = null;
        using var runner = RunnerWithMeanwhile(
            request => request.Subcommand == lastLook,
            () =>
            {
                File.SetLastWriteTimeUtc(Path.Combine(_repository.GitDirectory, "index"), DateTime.UtcNow);
                switching = SwitchAsync();
            },
            options);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<BranchChangedException>(() => WriteAsync(write, Writers.CreateTrusting(options, runner: runner), context));

        await switching.ShouldNotBeNull();
        _repository.Git("rev-parse", "main", "topic").Split('\n').ShouldBe([_second, _second]);

        async Task SwitchAsync()
        {
            await Task.Delay(200, Token);
            _repository.Git("symbolic-ref", "HEAD", "refs/heads/topic");
        }
    }

    [Theory]
    [InlineData("commit")]
    [InlineData("switch")]
    public async Task AWriteBeforeTheFirstCommit_IsNotRefused(string write)
    {
        using var empty = TestRepository.Create();
        empty.Git("config", "user.name", "Alice Example");
        empty.Git("config", "user.email", "alice@example.com");
        empty.Git("fetch", "--quiet", _repository.Path, "other:other");
        empty.WriteFile("new.txt", "new\n").Git("add", "new.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(empty.Path);

        await WriteAsync(write, Writers.CreateTrusting(), context);

        empty.Git("log", "-1", "--format=%s").ShouldBe(write == "commit" ? "New" : "Other");
    }

    /// <summary>The branches are at the same commit, so only the name tells them apart.</summary>
    [Theory]
    [InlineData("commit", "topic")]
    [InlineData("amend", "topic")]
    [InlineData("undo", "topic")]
    [InlineData("reset", "topic")]
    [InlineData("reset --soft", "topic")]
    [InlineData("edit", "topic")]
    [InlineData("commit", null)]
    [InlineData("amend", null)]
    [InlineData("undo", null)]
    [InlineData("reset", null)]
    [InlineData("edit", null)]
    public async Task AWriteAskedForBeforeASwitch_LeavesTheOtherBranchAlone(string write, string? now)
    {
        _repository.WriteFile("new.txt", "new\n").Git("add", "new.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        _repository.Git(now is null ? ["switch", "--quiet", "--detach"] : ["switch", "--quiet", now]);

        var changed = await Should.ThrowAsync<BranchChangedException>(() => WriteAsync(write, Writers.CreateTrusting(), context));

        changed.Message.ShouldBe($"Nothing was done: it was meant for the branch 'main', but {(now is null ? "no branch" : $"'{now}'")} is checked out now.");
        _repository.Git("rev-parse", "HEAD", "main", "topic").Split('\n').ShouldBe([_second, _second, _second]);
        _repository.Git("status", "--porcelain").ShouldBe("A  new.txt");
    }

    [Theory]
    [InlineData("--detach", null)]
    [InlineData("topic", "topic")]
    public async Task ACommit_GoesOnlyWhereTheUserSawIt(string checkedOut, string? seen)
    {
        _repository.WriteFile("new.txt", "new\n").Git("add", "new.txt");
        _repository.Git("switch", "--quiet", checkedOut);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<BranchChangedException>(() => CommitAsync(seen is null ? "topic" : null));
        var commit = await CommitAsync(seen);

        _repository.Git("rev-parse", "HEAD").ShouldBe(commit.Id);
        _repository.Git("rev-parse", "HEAD^", "main").Split('\n').ShouldBe([_second, _second]);

        Task<CommitResult> CommitAsync(string? branch) => CommitService.CommitAsync(Writers.CreateTrusting(), context, branch, seen: null, "New", amends: null, Timeout, Token);
    }

    [Theory]
    [InlineData("refs/heads/other", "other")]
    [InlineData("refs/reviews/other", "refs/reviews/other")]
    public async Task TheFirstCommit_GoesOnlyToTheBranchTheUserSaw(string head, string name)
    {
        using var empty = TestRepository.Create();
        empty.Git("config", "user.name", "Alice Example");
        empty.Git("config", "user.email", "alice@example.com");
        empty.WriteFile("new.txt", "new\n").Git("add", "new.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(empty.Path);
        empty.Git("symbolic-ref", "HEAD", head);

        var changed = await Should.ThrowAsync<BranchChangedException>(() => CommitAsync("main"));

        changed.Message.ShouldBe($"Nothing was done: it was meant for the branch 'main', but '{name}' is checked out now.");
        (await StatusService.GetStatusAsync(context, Token)).Branch.Head.ShouldBe(name);
        var first = await CommitAsync(name);
        var second = await CommitAsync(name);
        empty.Git("rev-parse", head, head + "^").Split('\n').ShouldBe([second.Id, first.Id]);

        Task<CommitResult> CommitAsync(string branch)
        {
            empty.WriteFile("new.txt", Guid.NewGuid().ToString()).Git("add", "new.txt");
            return CommitService.CommitAsync(Writers.CreateTrusting(), context, branch, seen: null, "New", amends: null, Timeout, Token);
        }
    }

    private static bool IsLookAtHead(GitRequest request) => request.Arguments is ["rev-parse", "HEAD", ..];

    /// <summary>Does something once, right after the first command that matches.</summary>
    private static ObservedGitRunner RunnerWithMeanwhile(Func<GitRequest, bool> after, Action meanwhile, GitOptions? options = null)
    {
        var isDone = false;
        return new ObservedGitRunner(Runners.Create(options))
        {
            Meanwhile = request =>
            {
                if (!isDone && after(request))
                {
                    isDone = true;
                    meanwhile();
                }
            },
        };
    }

    private Task WriteAsync(string write, RepositoryWriter writer, RepositoryContext context) => write switch
    {
        "merge" => OperationService.MergeAsync(writer, context, "main", _other, Timeout, Token),
        "rebase" => OperationService.RebaseAsync(writer, context, "main", _other, Timeout, Token),
        "cherry-pick" => OperationService.CherryPickAsync(writer, context, "main", _other, Timeout, Token),
        "revert" => OperationService.RevertAsync(writer, context, "main", _second, Timeout, Token),
        "reset" => ResetService.ResetAsync(writer, context, "main", _second, _first, ResetMode.Drop, evenIfPublished: false, Token),
        "reset --soft" => ResetService.ResetAsync(writer, context, "main", _second, _first, ResetMode.KeepStaged, evenIfPublished: false, Token),
        "undo" => UndoCommitService.UndoAsync(writer, context, "main", _second, evenIfPublished: true, Token),
        "commit" => CommitService.CommitAsync(writer, context, "main", seen: null, "New", amends: null, Timeout, Token),
        "amend" => CommitService.CommitAsync(writer, context, "main", seen: null, "Better", _second, Timeout, Token),
        "edit" => HistoryEditService.EditAsync(
            writer,
            _temp,
            context,
            new HistoryEdit("main", _second, [new HistoryEditStep(_first, HistoryEditAction.Keep, null), new HistoryEditStep(_second, HistoryEditAction.Squash, null)], EvenIfPublished: true),
            Timeout,
            Token),
        "switch" => BranchService.SwitchAsync(writer, context, "other", leftCommit: null, Token),
        "detach" => BranchService.DetachAsync(writer, context, _other, leftCommit: null, Token),
        "create" => BranchService.CreateAsync(writer, context, "created", _other, switchTo: true, leftCommit: null, Token),
        "stash" => StashWriteService.PushAsync(writer, context, message: null, includeUntracked: false, evenIfFiltered: false, Token),
        _ => throw new ArgumentOutOfRangeException(nameof(write), write, null),
    };
}
