using Burl.Core.Branches;
using Burl.Core.Operations;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Stashes;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.Writing;

/// <summary>git finds out that it cannot create a file only in the middle of a write; Burl does not start it.</summary>
public sealed class LongPathsTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly TestBackups _backups = new();

    /// <summary><c>topic</c> changes <c>a.txt</c> and adds a file whose path is too long; <c>main</c> has another commit.</summary>
    public LongPathsTests()
    {
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        _repository.WriteFile("a.txt", "base\n").WriteFile("main.txt", "base\n").Commit("Base");
        _repository.WriteFile("a.txt", "topic\n");
        _repository.Git("add", "a.txt");
        _repository.Git("branch", "topic", _repository.WriteCommitWithLongPath("Topic"));
        _repository.Git("reset", "--quiet", "--hard");
        _repository.WriteFile("main.txt", "main\n").Commit("Main");
    }

    public void Dispose()
    {
        _backups.Dispose();
        _repository.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RepositoryWriter Writer => Writers.Create();

    private string State() => string.Join('\n', _repository.Git("status", "--porcelain=v2", "--branch", "--untracked-files=all"), _repository.Git("for-each-ref"));

    private string Commit(string revision) => _repository.Git("rev-parse", revision);

    /// <summary>Like after a clone: the file is in HEAD and in the index, but not in the working tree.</summary>
    private void MissInHead(bool isDirectoryThere)
    {
        _repository.Git("branch", "side", "main~1");
        _repository.Git("update-ref", "HEAD", _repository.WriteCommitWithLongPath("Long"));
        _repository.Git("read-tree", "HEAD");
        if (isDirectoryThere)
        {
            Directory.CreateDirectory(_repository.FullPath("deep"));
        }
    }

    private Task DoAsync(string operation, RepositoryContext context) => operation switch
    {
        "switch" => BranchService.SwitchAsync(Writer, context, "topic", Token),
        "check out" => BranchService.DetachAsync(Writer, context, Commit("topic"), Token),
        "reset" => ResetService.ResetAsync(Writer, context, Commit("main"), Commit("main~1"), ResetMode.Drop, evenIfPublished: false, Token),
        "merge" or "fast-forward" => OperationService.MergeAsync(Writer, context, "main", "refs/heads/topic", Timeout, Token),
        "rebase" => OperationService.RebaseAsync(Writer, context, "main", "refs/heads/topic", Timeout, Token),
        "cherry-pick" => OperationService.CherryPickAsync(Writer, context, "main", Commit("topic"), Timeout, Token),
        "revert" => OperationService.RevertAsync(Writer, context, "main", Commit("main"), Timeout, Token),
        "stash" => StashWriteService.PushAsync(Writer, context, message: null, includeUntracked: true, Token),
        "merge side" => OperationService.MergeAsync(Writer, context, "main", "refs/heads/side", Timeout, Token),
        "rebase side" => OperationService.RebaseAsync(Writer, context, "main", "refs/heads/side", Timeout, Token),
        "discard" => DiscardService.DiscardAsync(Writer, _backups.Store, context, ["a.txt", TestRepository.LongPath], withoutBackup: false, Token),
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null),
    };

    private async Task RefusesAsync(string operation)
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = State();

        var refused = await Should.ThrowAsync<PathsTooLongException>(() => DoAsync(operation, context));

        refused.Paths.ShouldBe([TestRepository.LongPath]);
        refused.Message.ShouldStartWith($"Nothing was done: git cannot create '{TestRepository.LongPath}', because the path is too long. ");
        State().ShouldBe(before);
    }

    public static MatrixTheoryData<string, bool> Writes { get; } = new(
        ["switch", "check out", "fast-forward", "merge", "rebase", "cherry-pick", "reset", "revert"],
        [true, false]);

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task Write_IsNotStartedWhenGitCannotCreateAFile(string operation, bool isDirectoryThere)
    {
        if (isDirectoryThere)
        {
            Directory.CreateDirectory(_repository.FullPath("deep"));
        }

        switch (operation)
        {
            case "fast-forward":
                _repository.Git("reset", "--quiet", "--hard", "main~1");
                break;
            case "reset" or "revert":
                _repository.Git("update-ref", "HEAD", _repository.WriteCommitWithLongPath("Long"));
                _repository.Commit("Without it");
                break;
        }

        await RefusesAsync(operation);
    }

    /// <summary>git resets the working tree in all of these. When that fails, the changes of an automatic stash are nowhere.</summary>
    [Theory]
    [MemberData(nameof(Resets))]
    public async Task Changes_StayWhenGitCannotCreateAFileOfHead(string operation, bool isDirectoryThere)
    {
        MissInHead(isDirectoryThere);
        _repository.Git("config", "merge.autoStash", "true");
        _repository.Git("config", "rebase.autoStash", "true");
        _repository.WriteFile("main.txt", "mine\n").WriteFile("a.txt", "mine\n");

        await RefusesAsync(operation);

        File.ReadAllText(_repository.FullPath("main.txt")).ShouldBe("mine\n");
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("mine\n");
    }

    public static MatrixTheoryData<string, bool> Resets { get; } = new(["stash", "merge", "rebase side"], [true, false]);

    [Fact]
    public async Task Discard_OfAFileThatGitCannotCreateDiscardsNothing()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "git for Windows does not list the file as deleted.");
        MissInHead(isDirectoryThere: false);
        _repository.WriteFile("a.txt", "mine\n");

        await RefusesAsync("discard");

        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("mine\n");
    }

    [Fact]
    public async Task Rebase_IsNotStartedWhenItsAbortCouldNotFinish()
    {
        MissInHead(isDirectoryThere: true);

        await RefusesAsync("rebase side");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Writes_ThatLeaveSuchAFileAloneAreDone(bool isDirectoryThere)
    {
        MissInHead(isDirectoryThere);
        _repository.WriteFile("a.txt", "mine\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await StashWriteService.PushPathsAsync(Writer, context, message: null, ["a.txt"], Token)).ShouldBeTrue();

        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("base\n");
        await StashWriteService.ApplyAsync(Writer, context, Commit("stash@{0}"), pop: true, restoreIndex: false, Token);
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("mine\n");
    }

    [Fact]
    public async Task Switch_WritesALongPathThatTheUserAllows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has the setting.");
        _repository.Git("config", "core.longpaths", "true");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await DoAsync("switch", context);

        File.Exists(_repository.FullPath(TestRepository.LongPath)).ShouldBeTrue();
        State().ShouldNotContain(TestRepository.LongPath);
    }

    [Theory]
    [InlineData(@"C:\work", 251, false, false)]
    [InlineData(@"C:\work", 252, false, true)]
    [InlineData(@"C:\work\", 251, false, false)]
    [InlineData(@"C:\work", 252, true, false)]
    public void WindowsLimit_CountsTheWorkingTree(string workingTree, int length, bool areLongPathsOn, bool isTooLong)
    {
        LongPaths.IsTooLongForWindows(workingTree, "d/" + new string('x', length - 2), areLongPathsOn).ShouldBe(isTooLong);
    }

    [Theory]
    [InlineData(239, false, false)]
    [InlineData(240, false, true)]
    [InlineData(240, true, false)]
    [InlineData(256, true, true)]
    public void WindowsLimit_IsShorterForADirectory(int length, bool areLongPathsOn, bool isTooLong)
    {
        LongPaths.IsTooLongForWindows(@"C:\work", new string('x', length) + "/f", areLongPathsOn).ShouldBe(isTooLong);
    }
}
