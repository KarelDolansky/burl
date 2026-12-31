using Burl.Core.Committing;
using Burl.Core.Operations;
using Burl.Core.Remotes;
using Burl.Core.Repositories;
using Burl.Core.Storage;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.Writing;

/// <summary>Writes in a clone made with <c>--depth</c>, whose oldest commit looks to git like one without a parent.</summary>
public sealed class EarlierCommitsTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);
    private readonly TestRepository _source = TestRepository.Create();
    private readonly SessionTempDirectory _temp = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("burl-shallow-").FullName;
    private readonly string _remote;
    private readonly string _clone;
    private readonly string _two;
    private readonly string _three;
    private readonly string _four;

    public EarlierCommitsTests()
    {
        Commit("One");
        _two = Commit("Two");
        _three = Commit("Three");
        _four = Commit("Four");
        _source.Git("switch", "--quiet", "--create", "other", _two);
        Commit("Other");
        _source.Git("switch", "--quiet", "main");

        (_remote, _clone) = (Path.Combine(_folder, "remote.git"), Path.Combine(_folder, "clone"));
        GitCli.Expect(_folder, null, "clone", "--quiet", "--bare", _source.Path, _remote);
    }

    public void Dispose()
    {
        _source.Dispose();
        _temp.Dispose();
        TestDirectory.Delete(_folder);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RepositoryWriter Writer => Writers.CreateTrusting();

    /// <summary>Commits a file that no other commit has.</summary>
    private string Commit(string name)
    {
        _source.WriteFile(name + ".txt", name + "\n");
        return _source.Commit(name);
    }

    private string Git(params IReadOnlyList<string> arguments) => GitCli.Expect(_clone, null, arguments).Trim();

    private string RemoteMain() => GitCli.Expect(_remote, null, "rev-parse", "refs/heads/main").Trim();

    private async Task<RepositoryContext> CloneAsync(params IReadOnlyList<string> options)
    {
        GitCli.Expect(_folder, null, ["clone", "--quiet", .. options, new Uri(_remote).AbsoluteUri, _clone]);
        Git("config", "user.name", "Alice Example");
        Git("config", "user.email", "alice@example.com");
        return await Infrastructure.Repositories.OpenAsync(_clone);
    }

    private static Task<CommitResult> AmendAsync(RepositoryContext context, string commit) =>
        CommitService.CommitAsync(Writer, context, "main", seen: null, "Amended", commit, Timeout, Token);

    private Task<OperationOutcome> EditAsync(RepositoryContext context, params IReadOnlyList<HistoryEditStep> steps) =>
        HistoryEditService.EditAsync(Writer, _temp, context, new HistoryEdit("main", Git("rev-parse", "HEAD"), steps, EvenIfPublished: true), Timeout, Token);

    private static Task<PushResult> ForcePushAsync(RepositoryContext context) =>
        RemoteService.PushAsync(Writer, context, "main", remote: null, commit: null, forceWithLease: true, progress: null, Timeout, Token);

    /// <summary>Checks that the write is refused with the way out and changes nothing.</summary>
    private async Task RefusesAsync(string missingBefore, Func<Task> write)
    {
        var before = (Git("rev-parse", "HEAD"), Git("status", "--porcelain=v2"));

        var refused = await Should.ThrowAsync<EarlierCommitsMissingException>(write);

        refused.Message.ShouldContain($"before {missingBefore[..7]} ");
        refused.Message.ShouldContain("git fetch --unshallow");
        (Git("rev-parse", "HEAD"), Git("status", "--porcelain=v2")).ShouldBe(before);
    }

    [Fact]
    public async Task Writes_DoNotReplaceTheOldestCommitOrTakeItsFilesForItsChanges()
    {
        await using var context = await CloneAsync("--depth", "1");
        await File.WriteAllTextAsync(Path.Combine(_clone, "new.txt"), "new\n", Token);
        Git("add", "new.txt");

        await RefusesAsync(_four, () => AmendAsync(context, _four));
        await RefusesAsync(_four, () => UndoCommitService.UndoAsync(Writer, context, "main", _four, evenIfPublished: true, Token));
        Git("rm", "--quiet", "--force", "new.txt");
        await RefusesAsync(_four, () => EditAsync(context, new HistoryEditStep(_four, HistoryEditAction.Keep, "Reworded")));
        await RefusesAsync(_four, () => OperationService.RevertAsync(Writer, context, "main", _four, Timeout, Token));
    }

    [Fact]
    public async Task Writes_WorkOnTheCommitsAfterTheOldestOne()
    {
        await using var context = await CloneAsync("--depth", "3");

        await EditAsync(
            context,
            new HistoryEditStep(_three, HistoryEditAction.Keep, null),
            new HistoryEditStep(_four, HistoryEditAction.Squash, null));
        await AmendAsync(context, Git("rev-parse", "HEAD"));
        await ForcePushAsync(context);

        GitCli.Expect(_remote, null, "log", "--format=%s", "main").Split('\n', StringSplitOptions.RemoveEmptyEntries).ShouldBe(["Amended", "Two", "One"]);
        await RefusesAsync(_two, () => EditAsync(
            context,
            new HistoryEditStep(_two, HistoryEditAction.Keep, null),
            new HistoryEditStep(Git("rev-parse", "HEAD"), HistoryEditAction.Squash, null)));
    }

    [Fact]
    public async Task Operations_AreRefusedUntilTheCommitsThatTheyNeedAreHere()
    {
        await using var context = await CloneAsync("--depth", "1", "--no-single-branch");
        var other = Git("rev-parse", "origin/other");
        await RefusesAsync(other, () => OperationService.CherryPickAsync(Writer, context, "main", other, Timeout, Token));
        await RefusesAsync(_four, () => OperationService.RebaseAsync(Writer, context, "main", other, Timeout, Token));
        var merge = await Should.ThrowAsync<EarlierCommitsMissingException>(() => OperationService.MergeAsync(Writer, context, "main", "refs/remotes/origin/other", Timeout, Token));
        merge.Message.ShouldContain("no commit in common here");
        Git("rev-parse", "HEAD").ShouldBe(_four);

        Git("fetch", "--quiet", "--unshallow");

        (await OperationService.MergeAsync(Writer, context, "main", "refs/remotes/origin/other", Timeout, Token)).StoppedIn.ShouldBeNull();
        File.Exists(Path.Combine(_clone, "Other.txt")).ShouldBeTrue();
    }

    [Theory]
    [InlineData(PullMode.Merge)]
    [InlineData(PullMode.Rebase)]
    public async Task PullAsync_DoesNotApplyAllFilesOfTheOldestCommit(PullMode mode)
    {
        await using var context = await CloneAsync("--depth", "1");
        Git("branch", "--quiet", "--move", "topic");
        Git("config", "branch.topic.merge", "refs/heads/other");
        Git("config", "remote.origin.fetch", "+refs/heads/*:refs/remotes/origin/*");
        Git("fetch", "--quiet", "--depth", "1");

        var refused = await Should.ThrowAsync<EarlierCommitsMissingException>(() => RemoteService.PullAsync(Writer, context, "topic", mode, progress: null, Timeout, Token));

        refused.Message.ShouldContain("git fetch --unshallow");
        Git("rev-parse", "HEAD").ShouldBe(_four);
        Git("status", "--porcelain").ShouldBeEmpty();
    }

    /// <summary>git compares with the last fetched commit of the branch also when a fetch leaves the branch out.</summary>
    [Fact]
    public async Task PushAsync_DoesNotReplaceTheHistoryOfABranchThatAFetchLeavesOut()
    {
        await using var context = await CloneAsync("--depth", "1");
        Git("config", "--add", "remote.origin.fetch", "^refs/heads/ma*");
        Git("commit", "--quiet", "--amend", "--message", "Amended in a terminal");

        await Should.ThrowAsync<EarlierCommitsMissingException>(() =>
            RemoteService.PushAsync(Writer, context, "main", "origin", commit: null, forceWithLease: true, progress: null, Timeout, Token));

        RemoteMain().ShouldBe(_four);
    }

    [Fact]
    public async Task PushAsync_DoesNotReplaceTheHistoryThatTheCloneDoesNotHave()
    {
        await using var context = await CloneAsync("--depth", "1");
        Git("commit", "--quiet", "--amend", "--message", "Amended in a terminal");
        await File.WriteAllTextAsync(Path.Combine(_clone, "new.txt"), "new\n", Token);
        Git("add", "new.txt");
        Git("commit", "--quiet", "--message", "Newer");

        var refused = await Should.ThrowAsync<EarlierCommitsMissingException>(() => ForcePushAsync(context));

        refused.Message.ShouldContain($"'git reset --soft {_four[..7]}'");
        RemoteMain().ShouldBe(_four);

        Git("reset", "--quiet", "--soft", _four[..7]);
        Git("commit", "--quiet", "--message", "Again");
        await RemoteService.PushAsync(Writer, context, "main", remote: null, commit: null, forceWithLease: false, progress: null, Timeout, Token);
        GitCli.Expect(_remote, null, "log", "--format=%s", "main").Split('\n', StringSplitOptions.RemoveEmptyEntries).ShouldBe(["Again", "Four", "Three", "Two", "One"]);
        Git("ls-files", "new.txt").ShouldBe("new.txt");
    }

    [Fact]
    public async Task TheFirstCommitOfAProjectIsAmendedAndPushedAgain()
    {
        _source.Git("switch", "--quiet", "--orphan", "fresh");
        var first = Commit("First");
        GitCli.Expect(_remote, null, "fetch", "--quiet", "--force", _source.Path, "fresh:main");
        await using var context = await CloneAsync();

        await AmendAsync(context, first);
        var rejected = await Should.ThrowAsync<PushRejectedException>(() =>
            RemoteService.PushAsync(Writer, context, "main", remote: null, commit: null, forceWithLease: false, progress: null, Timeout, Token));
        rejected.Replaced.ShouldNotBeNull().IsWholeBranch.ShouldBeTrue();
        await ForcePushAsync(context);

        RemoteMain().ShouldBe(Git("rev-parse", "HEAD"));
    }
}
