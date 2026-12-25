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

/// <summary>
/// A clone made with <c>--filter=blob:none</c> has only the files that were checked out once. git deletes files before
/// it asks for the missing ones, so a write must not start when they cannot be downloaded.
/// </summary>
public sealed class PartialCloneWriteTests : IDisposable
{
    private const string Mine = "mine\n";
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);
    private static readonly Dictionary<string, string> NoLazyFetch = new() { ["GIT_NO_LAZY_FETCH"] = "1" };
    private readonly TestRepository _source = TestRepository.Create();
    private readonly TestRepository _clone = TestRepository.Create();
    private readonly SessionTempDirectory _temp = new();
    private readonly TestBackups _backups = new();

    public PartialCloneWriteTests()
    {
        Assert.SkipUnless(new GitCapabilities(InstalledGit.Version).NoLazyFetch, "Burl opens a partial clone only with git 2.44 or newer.");
        _source.Git("config", "uploadpack.allowFilter", "true");
        _source.Git("config", "uploadpack.allowAnySHA1InWant", "true");
        _source.WriteFile("a.txt", "first\n").WriteFile("work.txt", "work\n").Commit("First");
        _source.WriteFile("a.txt", "base\n").Commit("Base");
        _source.Git("switch", "--quiet", "--create", "topic");
        _source.WriteFile("a.txt", "topic\n").WriteFile("topic.txt", "topic\n").Commit("Topic");
        _source.Git("switch", "--quiet", "main");
        _source.WriteFile("main.txt", "main\n").Commit("Main");

        _clone.Git("remote", "add", "origin", new Uri(_source.Path).AbsoluteUri);
        _clone.Git("config", "remote.origin.promisor", "true");
        _clone.Git("config", "remote.origin.partialclonefilter", "blob:none");
        _clone.Git("config", "user.name", "Alice Example");
        _clone.Git("config", "user.email", "alice@example.com");
        _clone.Git("fetch", "--quiet", "origin");
        _clone.Git("branch", "topic", "origin/topic");
        _clone.Git("reset", "--quiet", "--hard", "origin/main");
        _clone.Git("branch", "--quiet", "--set-upstream-to", "origin/main");
        _clone.WriteFile("work.txt", Mine);
    }

    public void Dispose()
    {
        _backups.Dispose();
        _temp.Dispose();
        _clone.Dispose();
        _source.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RepositoryWriter Writer => Writers.CreateTrusting();

    private string State() =>
        string.Join('\n', GitCli.Run(_clone.Path, NoLazyFetch, "status", "--porcelain=v2", "--branch").StandardOutput, _clone.Git("for-each-ref"), _clone.Git("stash", "list"));

    private string Read(string path) => File.ReadAllText(_clone.FullPath(path));

    private bool IsHere(string revision) => GitCli.Run(_clone.Path, NoLazyFetch, "cat-file", "-e", revision).ExitCode == 0;

    private async Task DoAsync(string operation, RepositoryContext context)
    {
        var head = _clone.Git("rev-parse", "HEAD");
        var topic = _clone.Git("rev-parse", "topic");
        switch (operation)
        {
            case "switch":
                await BranchService.SwitchAsync(Writer, context, "topic", Token);
                break;
            case "detach":
                await BranchService.DetachAsync(Writer, context, topic, Token);
                break;
            case "create":
                await BranchService.CreateAsync(Writer, context, "new", "refs/heads/topic", switchTo: true, Token);
                break;
            case "reset":
                await ResetService.ResetAsync(Writer, context, head, topic, ResetMode.Drop, evenIfPublished: true, Token);
                break;
            case "mixed reset":
                await ResetService.ResetAsync(Writer, context, head, _clone.Git("rev-parse", "origin/main~2"), ResetMode.KeepUnstaged, evenIfPublished: true, Token);
                break;
            case "merge":
                await OperationService.MergeAsync(Writer, context, "main", "refs/heads/topic", Timeout, Token);
                break;
            case "rebase":
                await OperationService.RebaseAsync(Writer, context, "main", "refs/heads/topic", Timeout, Token);
                break;
            case "cherry-pick":
                await OperationService.CherryPickAsync(Writer, context, "main", topic, Timeout, Token);
                break;
            case "revert":
                await OperationService.RevertAsync(Writer, context, "main", _clone.Git("rev-parse", "HEAD^"), Timeout, Token);
                break;
            case "discard":
                await DiscardService.DiscardAsync(Writer, _backups.Store, context, ["a.txt"], withoutBackup: false, Token);
                break;
            case "stash":
                await StashWriteService.PushAsync(Writer, context, message: null, includeUntracked: false, Token);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(operation), operation, null);
        }
    }

    /// <summary>The user's change stays in the way of nothing, except for a rebase; a discard and a stash need contents after a reset.</summary>
    private void Prepare(string operation)
    {
        if (operation is "rebase")
        {
            _clone.Git("restore", "work.txt");
        }

        if (operation is "discard" or "stash")
        {
            _clone.Git("read-tree", "origin/main~2");
            _clone.Git("update-ref", "HEAD", "origin/main~2");
        }
    }

    [Theory]
    [InlineData("switch", "topic\n")]
    [InlineData("detach", "topic\n")]
    [InlineData("create", "topic\n")]
    [InlineData("reset", "topic\n")]
    [InlineData("mixed reset", "base\n")]
    [InlineData("merge", "topic\n")]
    [InlineData("rebase", "topic\n")]
    [InlineData("cherry-pick", "topic\n")]
    [InlineData("revert", "first\n")]
    [InlineData("discard", "first\n")]
    [InlineData("stash", "first\n")]
    public async Task Write_DownloadsTheContentsItNeeds(string operation, string expected)
    {
        Prepare(operation);
        await using var context = await Infrastructure.Repositories.OpenAsync(_clone.Path);
        IsHere("topic:a.txt").ShouldBeFalse();
        IsHere("origin/main~2:a.txt").ShouldBeFalse();

        await DoAsync(operation, context);

        Read("a.txt").ShouldBe(expected);
        Read("work.txt").ShouldBe(operation is "stash" or "rebase" ? "work\n" : Mine);
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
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
    [InlineData("discard")]
    [InlineData("stash")]
    public async Task Write_IsNotStartedWhenTheContentsCannotBeDownloaded(string operation)
    {
        Prepare(operation);
        _clone.Git("remote", "set-url", "origin", new Uri(_clone.FullPath("no-such-repository")).AbsoluteUri);
        await using var context = await Infrastructure.Repositories.OpenAsync(_clone.Path);
        var before = State();

        var failure = await Should.ThrowAsync<ContentsNotDownloadedException>(() => DoAsync(operation, context));

        failure.Message.ShouldStartWith("Nothing was done: ");
        failure.Output.ShouldContain("no-such-repository");
        State().ShouldBe(before);
        Read("a.txt").ShouldBe("base\n");
        Read("main.txt").ShouldBe("main\n");
        Read("work.txt").ShouldBe(operation == "rebase" ? "work\n" : Mine);
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
    }

    [Fact]
    public async Task ResetAsync_ThatKeepsTheFiles_ChangesNothingWithoutTheContents()
    {
        _clone.Git("remote", "set-url", "origin", new Uri(_clone.FullPath("no-such-repository")).AbsoluteUri);
        await using var context = await Infrastructure.Repositories.OpenAsync(_clone.Path);
        var before = State();

        await Should.ThrowAsync<GitRefusedException>(() => DoAsync("mixed reset", context));

        State().ShouldBe(before);
    }

    [Fact]
    public async Task SwitchAsync_NeedsNoRemoteWhenAllContentsAreHere()
    {
        _clone.Git("cat-file", "-e", "topic:a.txt");
        _clone.Git("cat-file", "-e", "topic:topic.txt");
        _clone.Git("remote", "set-url", "origin", new Uri(_clone.FullPath("no-such-repository")).AbsoluteUri);
        await using var context = await Infrastructure.Repositories.OpenAsync(_clone.Path);

        await DoAsync("switch", context);

        Read("a.txt").ShouldBe("topic\n");
    }

    [Fact]
    public async Task PullAndPush_WorkInAPartialClone()
    {
        _clone.Git("restore", "work.txt");
        _source.WriteFile("a.txt", "newer\n").Commit("Newer");
        _source.Git("config", "receive.denyCurrentBranch", "ignore");
        await using var context = await Infrastructure.Repositories.OpenAsync(_clone.Path);

        await RemoteService.PullAsync(Writer, context, "main", PullMode.Default, progress: null, Timeout, Token);
        Read("a.txt").ShouldBe("newer\n");

        _clone.WriteFile("b.txt", "b\n").Commit("Mine");
        await RemoteService.PushAsync(Writer, context, "main", remote: null, forceWithLease: false, progress: null, Timeout, Token);
        _source.Git("log", "-1", "--format=%s").ShouldBe("Mine");
    }
}
