using Burl.Core.Branches;
using Burl.Core.Committing;
using Burl.Core.Git;
using Burl.Core.Operations;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Storage;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Trust;
using Burl.Core.Writing;
using Burl.Testing;
using NSubstitute;

namespace Burl.Core.Tests.Operations;

public sealed class OperationServiceTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly TestBackups _backups = new();
    private readonly SessionTempDirectory _temp = new();
    private readonly string _base;

    public OperationServiceTests()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.WriteFile("b.txt", "b\n");
        _base = _repository.Commit("Base");
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
    }

    public void Dispose()
    {
        _backups.Dispose();
        _temp.Dispose();
        _repository.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RepositoryWriter Writer => Writers.Create();

    /// <summary>main changes <paramref name="mainFile"/>, topic changes <paramref name="topicFile"/>; HEAD stays on main.</summary>
    private void Diverge(string mainFile, string mainContent, string topicFile, string topicContent)
    {
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.WriteFile(topicFile, topicContent);
        _repository.Commit("Topic");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile(mainFile, mainContent);
        _repository.Commit("Main");
    }

    /// <summary>main changes a.txt; topic, the branch switched to, has a commit with each of the messages that changes it too.</summary>
    private void DivergeWithMessages(params string[] messages)
    {
        _repository.WriteFile("a.txt", "main\n");
        _repository.Commit("Main");
        _repository.Git("switch", "--quiet", "--create", "topic", _base);
        foreach (var message in messages)
        {
            _repository.WriteFile("a.txt", message + "\n");
            _repository.Commit(message);
        }
    }

    private void Resolve(string content)
    {
        _repository.WriteFile("a.txt", content);
        _repository.Git("add", "a.txt");
    }

    private string Message(string revision) => _repository.Git("log", "-1", "--format=%B", revision).TrimEnd();

    [Fact]
    public async Task MergeAsync_MergesWithGitsMessage()
    {
        Diverge("a.txt", "main\n", "b.txt", "topic\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var outcome = await OperationService.MergeAsync(Writer, context, "main", "refs/heads/topic", Timeout, Token);

        outcome.StoppedIn.ShouldBeNull();
        _repository.Git("log", "-1", "--format=%s").ShouldBe("Merge branch 'topic'");
        _repository.Git("rev-list", "--count", "--merges", "HEAD").ShouldBe("1");
    }

    [Fact]
    public async Task AHeldLockIsReportedByAFastForwardAndARebase()
    {
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.WriteFile("b.txt", "topic\n");
        _repository.Commit("Topic");
        _repository.Git("switch", "--quiet", "main");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var lockFile = Path.Combine(_repository.GitDirectory, "index.lock");
        await File.WriteAllTextAsync(lockFile, "", Token);

        var merge = await Should.ThrowAsync<RepositoryLockedException>(() =>
            OperationService.MergeAsync(Writer, context, "main", "refs/heads/topic", Timeout, Token));
        var rebase = await Should.ThrowAsync<RepositoryLockedException>(() =>
            OperationService.RebaseAsync(Writer, context, "main", "refs/heads/topic", Timeout, Token));

        merge.Message.ShouldContain("index.lock");
        rebase.Message.ShouldContain("index.lock");
        _repository.Git("rev-parse", "HEAD").ShouldBe(_base);
        File.Exists(lockFile).ShouldBeTrue();
    }

    [Fact]
    public async Task MergeAsync_StopsWithConflictsAndDetailsDescribeIt_ThenAbortRestoresTheBranch()
    {
        Diverge("a.txt", "main\n", "a.txt", "topic\n");
        var head = _repository.Git("rev-parse", "HEAD");
        var topic = _repository.Git("rev-parse", "topic");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var outcome = await OperationService.MergeAsync(Writer, context, "main", "refs/heads/topic", Timeout, Token);

        outcome.StoppedIn.ShouldBe(OperationInProgress.Merge);
        var details = await OperationDetails.ReadAsync(context, Token);
        details.Operation.ShouldBe(OperationInProgress.Merge);
        details.Incoming.ShouldBe(topic);
        details.Message.ShouldNotBeNull().ShouldStartWith("Merge branch 'topic'");
        (await OperationService.PathsWithConflictMarkersAsync(context, ["a.txt", "b.txt"], Token)).ShouldBe(["a.txt"]);

        await Should.ThrowAsync<OperationInProgressException>(() =>
            OperationService.RebaseAsync(Writer, context, "main", "refs/heads/topic", Timeout, Token));

        await OperationSteps.AbortAsync(Writer, _backups.Store, context, withoutBackup: false, Token);

        _repository.Git("rev-parse", "HEAD").ShouldBe(head);
        _repository.Git("status", "--porcelain").ShouldBeEmpty();
        (await OperationDetails.ReadAsync(context, Token)).Operation.ShouldBeNull();
    }

    [Theory]
    [InlineData("#")]
    [InlineData(";")]
    [InlineData("auto")]
    public async Task TheMessageOfAStoppedOperationHasNoneOfGitsComments(string commentCharacter)
    {
        Assert.SkipWhen(commentCharacter == "auto" && InstalledGit.Version >= new GitVersion(3, 0, 0), "git 3.0 knows no 'auto'.");
        const string Subject = "Topic; Conflicts:";
        _repository.Git("config", "core.commentChar", commentCharacter);
        Diverge("a.txt", "main\n", "a.txt", "topic\n");
        _repository.Git("switch", "--quiet", "topic");
        _repository.Git("commit", "--quiet", "--amend", "--cleanup=whitespace", "--message", $"{Subject}\n\nBody\n# Heading\n; Note\nEnd");
        _repository.Git("switch", "--quiet", "main");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await OperationService.MergeAsync(Writer, context, "main", "refs/heads/topic", Timeout, Token)).StoppedIn.ShouldBe(OperationInProgress.Merge);
        (await OperationDetails.ReadAsync(context, Token)).Message.ShouldBe("Merge branch 'topic'");
        await OperationSteps.AbortAsync(Writer, _backups.Store, context, withoutBackup: false, Token);

        (await OperationService.CherryPickAsync(Writer, context, "main", _repository.Git("rev-parse", "topic"), Timeout, Token)).StoppedIn.ShouldBe(OperationInProgress.CherryPick);
        (await OperationDetails.ReadAsync(context, Token)).Message.ShouldBe($"{Subject}\n\nBody\n# Heading\n; Note\nEnd");
    }

    [Fact]
    public async Task CherryPickAsync_AppliesTheCommitWithItsMessageAndAuthor()
    {
        Diverge("a.txt", "main\n", "b.txt", "topic\n");
        var main = _repository.Git("rev-parse", "HEAD");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var outcome = await OperationService.CherryPickAsync(Writer, context, "main", _repository.Git("rev-parse", "topic"), Timeout, Token);

        outcome.StoppedIn.ShouldBeNull();
        _repository.Git("rev-parse", "HEAD~1").ShouldBe(main);
        _repository.Git("log", "-1", "--format=%s %an").ShouldBe(_repository.Git("log", "-1", "--format=%s %an", "topic"));
        File.ReadAllText(_repository.FullPath("b.txt")).ShouldBe("topic\n");
    }

    [Fact]
    public async Task CherryPickAsync_ThatStoppedIsConcludedByACommitWithTheOriginalAuthor()
    {
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.WriteFile("a.txt", "topic\n");
        _repository.Git("commit", "--quiet", "--all", "--author", "Bob Example <bob@example.com>", "--message", "Topic by Bob");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("a.txt", "main\n");
        _repository.Commit("Main");
        var topic = _repository.Git("rev-parse", "topic");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var outcome = await OperationService.CherryPickAsync(Writer, context, "main", topic, Timeout, Token);

        outcome.StoppedIn.ShouldBe(OperationInProgress.CherryPick);
        var details = await OperationDetails.ReadAsync(context, Token);
        details.Incoming.ShouldBe(topic);
        details.Message.ShouldBe("Topic by Bob");

        await OperationService.TakeSideAsync(Writer, _backups.Store, context, ["a.txt"], ConflictSide.Incoming, withoutBackup: false, Token);
        await StagingService.StageAsync(Writer, context, ["a.txt"], Token);
        await OperationSteps.CommitAsync(Writer, context, "main", details.Message!, Timeout, Token);

        _repository.Git("log", "-1", "--format=%s|%an|%cn").ShouldBe("Topic by Bob|Bob Example|Alice Example");
        (await OperationDetails.ReadAsync(context, Token)).Operation.ShouldBeNull();
    }

    [Fact]
    public async Task CherryPickAsync_OfChangesTheBranchHasIsTakenBack()
    {
        Diverge("a.txt", "same\n", "a.txt", "same\n");
        var head = _repository.Git("rev-parse", "HEAD");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<NothingToApplyException>(() =>
            OperationService.CherryPickAsync(Writer, context, "main", "refs/heads/topic", Timeout, Token))).Message.ShouldContain("cherry-pick");

        _repository.Git("rev-parse", "HEAD").ShouldBe(head);
        (await OperationDetails.ReadAsync(context, Token)).Operation.ShouldBeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("b.txt")]
    [InlineData("new.txt")]
    public async Task RevertAsync_OfChangesTheBranchDoesNotHaveMakesNoCommit(string? locallyChanged)
    {
        _repository.WriteFile("a.txt", "second\n");
        var second = _repository.Commit("Second");
        _repository.WriteFile("a.txt", "a\n");
        var head = _repository.Commit("Back");
        if (locallyChanged is not null)
        {
            _repository.WriteFile(locallyChanged, "local\n");
        }

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<NothingToApplyException>(() =>
            OperationService.RevertAsync(Writer, context, "main", second, Timeout, Token))).Message.ShouldContain("revert");

        _repository.Git("rev-parse", "HEAD").ShouldBe(head);
        (await OperationDetails.ReadAsync(context, Token)).Operation.ShouldBeNull();
    }

    [Fact]
    public async Task CherryPickAsync_RefusesAMergeCommit()
    {
        Diverge("a.txt", "main\n", "b.txt", "topic\n");
        _repository.Git("merge", "--quiet", "--no-edit", "topic");
        var merge = _repository.Git("rev-parse", "HEAD");
        _repository.Git("switch", "--quiet", "--create", "other", _base);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<GitRefusedException>(() =>
            OperationService.CherryPickAsync(Writer, context, "other", merge, Timeout, Token))).Output.ShouldContain("is a merge");
        (await OperationDetails.ReadAsync(context, Token)).Operation.ShouldBeNull();
    }

    [Fact]
    public async Task RevertAsync_AddsTheReverse_AndAbortTakesAStoppedOneBack()
    {
        _repository.Git("config", "revert.reference", "true");
        _repository.WriteFile("a.txt", "second\n");
        var second = _repository.Commit("Second");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await OperationService.RevertAsync(Writer, context, "main", second, Timeout, Token)).StoppedIn.ShouldBeNull();
        _repository.Git("log", "-1", "--format=%s").ShouldBe("Revert \"Second\"");
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("a\n");

        _repository.WriteFile("a.txt", "third\n");
        var third = _repository.Commit("Third");
        (await OperationService.RevertAsync(Writer, context, "main", second, Timeout, Token)).StoppedIn.ShouldBe(OperationInProgress.Revert);
        var details = await OperationDetails.ReadAsync(context, Token);
        details.Incoming.ShouldBe(second);
        details.Message.ShouldNotBeNull().ShouldStartWith("Revert \"Second\"");

        await OperationSteps.AbortAsync(Writer, _backups.Store, context, withoutBackup: false, Token);

        _repository.Git("rev-parse", "HEAD").ShouldBe(third);
        _repository.Git("status", "--porcelain").ShouldBeEmpty();
    }

    [Fact]
    public async Task PathsWithConflictMarkersAsync_FindsMarkersOfAnotherSize()
    {
        _repository.WriteFile(".gitattributes", "a.txt conflict-marker-size=10\n");
        _repository.Commit("Longer markers");
        Diverge("a.txt", "main\n", "a.txt", "topic\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        await OperationService.MergeAsync(Writer, context, "main", "refs/heads/topic", Timeout, Token);

        File.ReadAllText(_repository.FullPath("a.txt")).ShouldStartWith("<<<<<<<<<< HEAD\n");
        (await OperationService.PathsWithConflictMarkersAsync(context, ["a.txt"], Token)).ShouldBe(["a.txt"]);
    }

    [Fact]
    public async Task TakeSideAsync_KeepsOneVersionOfAConflictedFile()
    {
        Diverge("a.txt", "main\n", "a.txt", "topic\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        await OperationService.MergeAsync(Writer, context, "main", "refs/heads/topic", Timeout, Token);

        await OperationService.TakeSideAsync(Writer, _backups.Store, context, ["a.txt"], ConflictSide.Incoming, withoutBackup: false, Token);

        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("topic\n");
        (await OperationService.PathsWithConflictMarkersAsync(context, ["a.txt"], Token)).ShouldBeEmpty();

        await OperationService.TakeSideAsync(Writer, _backups.Store, context, ["a.txt"], ConflictSide.Head, withoutBackup: false, Token);

        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("main\n");
        await Should.ThrowAsync<ArgumentException>(() =>
            OperationService.TakeSideAsync(Writer, _backups.Store, context, ["b.txt"], ConflictSide.Head, withoutBackup: false, Token));
    }

    [Fact]
    public async Task TakeSideAsync_TellsAFailedPostCheckoutHookFromARefusal()
    {
        Diverge("a.txt", "main\n", "a.txt", "topic\n");
        _repository.TryGit("merge", "topic").ExitCode.ShouldBe(1);
        _repository.WriteHook("post-checkout", "#!/bin/sh\necho 'tool not found' >&2\nexit 2\n");
        var writer = Writers.CreateTrusting();
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failed = await Should.ThrowAsync<DiscardHookFailedException>(() =>
            OperationService.TakeSideAsync(writer, _backups.Store, context, ["a.txt"], ConflictSide.Incoming, withoutBackup: false, Token));

        failed.Output.ShouldBe("tool not found");
        failed.Result.Paths.ShouldBe(["a.txt"]);
        failed.Result.BackupId.ShouldNotBeNull();
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("topic\n");
    }

    [Fact]
    public async Task TakeSideAsync_DeletesAFileThatTheSideDoesNotHave()
    {
        _repository.WriteFile("docs/guide/old.txt", "old\n");
        _repository.Commit("Add a guide");
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.DeleteFile("docs/guide/old.txt");
        _repository.WriteFile("a.txt", "topic\n");
        _repository.Commit("Topic");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("docs/guide/old.txt", "main\n").WriteFile("a.txt", "main\n");
        _repository.Commit("Main");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        await OperationService.MergeAsync(Writer, context, "main", "refs/heads/topic", Timeout, Token);

        await OperationService.TakeSideAsync(Writer, _backups.Store, context, ["docs/guide/old.txt", "a.txt"], ConflictSide.Incoming, withoutBackup: false, Token);

        Directory.Exists(_repository.FullPath("docs")).ShouldBeFalse();
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("topic\n");
        _repository.Git("status", "--porcelain").ShouldBe("UU a.txt\nUD docs/guide/old.txt");

        await OperationService.TakeSideAsync(Writer, _backups.Store, context, ["docs/guide/old.txt"], ConflictSide.Head, withoutBackup: false, Token);

        File.ReadAllText(_repository.FullPath("docs/guide/old.txt")).ShouldBe("main\n");

        await OperationService.TakeSideAsync(Writer, _backups.Store, context, ["docs/guide/old.txt"], ConflictSide.Incoming, withoutBackup: false, Token);
        await StagingService.StageAsync(Writer, context, ["docs/guide/old.txt", "a.txt"], Token);

        _repository.Git("status", "--porcelain").ShouldBe("M  a.txt\nD  docs/guide/old.txt");
    }

    [Fact]
    public async Task TakeSideAsync_LeavesTheCommitOfASubmoduleToTheUser()
    {
        string CommitOfSubmodule(string message)
        {
            var commit = _repository.Git("commit-tree", "-m", message, "HEAD^{tree}");
            _repository.Git("update-index", "--add", "--cacheinfo", $"160000,{commit},lib");
            _repository.Git("commit", "--quiet", "-m", message);
            return commit;
        }

        CommitOfSubmodule("Add lib");
        _repository.Git("switch", "--quiet", "--create", "topic");
        CommitOfSubmodule("Topic");
        _repository.Git("switch", "--quiet", "main");
        CommitOfSubmodule("Main");
        _repository.TryGit("merge", "topic").ExitCode.ShouldBe(1);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<ArgumentException>(() =>
            OperationService.TakeSideAsync(Writer, _backups.Store, context, ["lib"], ConflictSide.Incoming, withoutBackup: false, Token));

        refused.Message.ShouldStartWith("'lib' is a submodule");
    }

    [Fact]
    public async Task PathsWithConflictMarkersAsync_DoesNotReadTheTargetOfALink()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating a link needs a privilege there.");
        var marked = _repository.FullPath("marked");
        void Link(string target, string message)
        {
            File.Delete(_repository.FullPath("link"));
            File.CreateSymbolicLink(_repository.FullPath("link"), target);
            _repository.Commit(message);
        }

        _repository.WriteFile("marked", "<<<<<<< HEAD\n");
        Link("a.txt", "Add a link");
        _repository.Git("switch", "--quiet", "--create", "topic");
        Link("nowhere", "Topic");
        _repository.Git("switch", "--quiet", "main");
        Link(marked, "Main");
        _repository.TryGit("merge", "topic").ExitCode.ShouldBe(1);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await OperationService.PathsWithConflictMarkersAsync(context, ["link"], Token)).ShouldBeEmpty();

        await OperationService.TakeSideAsync(Writer, _backups.Store, context, ["link"], ConflictSide.Incoming, withoutBackup: false, Token);

        new FileInfo(_repository.FullPath("link")).LinkTarget.ShouldBe("nowhere");
        (await OperationService.PathsWithConflictMarkersAsync(context, ["link"], Token)).ShouldBeEmpty();
    }

    [Fact]
    public async Task RebaseAsync_StopsAtAConflict_ContinuesWithTheMessageAndFinishes()
    {
        Diverge("a.txt", "main\n", "a.txt", "topic\n");
        _repository.Git("switch", "--quiet", "topic");
        _repository.WriteFile("c.txt", "c\n");
        _repository.Commit("Topic second");
        var main = _repository.Git("rev-parse", "main");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var outcome = await OperationService.RebaseAsync(Writer, context, "topic", "refs/heads/main", Timeout, Token);

        outcome.StoppedIn.ShouldBe(OperationInProgress.Rebase);
        var details = await OperationDetails.ReadAsync(context, Token);
        details.Branch.ShouldBe("topic");
        details.Onto.ShouldBe(main);
        details.Step.ShouldBe(1);
        details.Total.ShouldBe(2);
        details.StoppedAt.ShouldBe(_repository.Git("rev-parse", "topic~1"));

        var unresolved = await Should.ThrowAsync<ConflictsUnresolvedException>(() => OperationSteps.ContinueAsync(Writer, context, Timeout, Token));
        unresolved.Paths.ShouldBe(["a.txt"]);

        _repository.WriteFile("a.txt", "resolved\n");
        _repository.Git("add", "a.txt");
        var finished = await OperationSteps.ContinueAsync(Writer, context, Timeout, Token);

        finished.StoppedIn.ShouldBeNull();
        _repository.Git("log", "--format=%s", "main..topic").ShouldBe("Topic second\nTopic");
        _repository.Git("rev-parse", "topic~2").ShouldBe(main);
    }

    [Fact]
    public async Task ContinueRebaseAsync_KeepsMessageLinesThatStartWithTheCommentCharacter()
    {
        const string First = "#12 Fix it\n\nBody\n# Heading\nEnd";
        const string Second = "#13 Fix it again";
        DivergeWithMessages(First, Second);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await OperationService.RebaseAsync(Writer, context, "topic", "refs/heads/main", Timeout, Token)).StoppedIn.ShouldBe(OperationInProgress.Rebase);
        Resolve("first\n");
        (await OperationSteps.ContinueAsync(Writer, context, Timeout, Token)).StoppedIn.ShouldBe(OperationInProgress.Rebase);
        Resolve("second\n");
        (await OperationSteps.ContinueAsync(Writer, context, Timeout, Token)).StoppedIn.ShouldBeNull();

        Message("topic~1").ShouldBe(First);
        Message("topic").ShouldBe(Second);
    }

    [Fact]
    public async Task ContinueRebaseAsync_LeavesTheConflictedFilesOutOfAMessageOfARebaseStartedElsewhere()
    {
        DivergeWithMessages("Topic", "Topic second");
        GitCli.Run(_repository.Path, null, "rebase", "main").ExitCode.ShouldBe(1);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        Resolve("first\n");
        (await OperationSteps.ContinueAsync(Writer, context, Timeout, Token)).StoppedIn.ShouldBe(OperationInProgress.Rebase);
        Resolve("second\n");
        (await OperationSteps.ContinueAsync(Writer, context, Timeout, Token)).StoppedIn.ShouldBeNull();

        Message("topic~1").ShouldBe("Topic");
        Message("topic").ShouldBe("Topic second");
    }

    [Theory]
    [InlineData("#12 Fix it")]
    [InlineData("#12 Fix it\n\nBody\n# Heading\nEnd")]
    [InlineData("#12 Fix it\n\nBody\n# Heading\nEnd", "edit")]
    [InlineData("Paste\n\n# ------------------------ >8 ------------------------\nBelow\n# Heading")]
    public async Task ContinueRebaseAsync_KeepsTheWholeMessageAlsoInARebaseStartedElsewhere(string message, string command = "pick")
    {
        DivergeWithMessages(message, message + "\nAgain");
        GitCli.Run(_repository.Path, null, "-c", $"sequence.editor=sed -i 's/^pick/{command}/'", "rebase", "--interactive", "main").ExitCode.ShouldBe(1);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        Resolve("first\n");
        (await OperationSteps.ContinueAsync(Writer, context, Timeout, Token)).StoppedIn.ShouldBe(OperationInProgress.Rebase);
        Resolve("second\n");
        (await OperationSteps.ContinueAsync(Writer, context, Timeout, Token)).StoppedIn.ShouldBeNull();

        Message("topic~1").ShouldBe(message);
        Message("topic").ShouldBe(message + "\nAgain");
    }

    /// <summary>What git writes for the user below a message must not get into the message.</summary>
    [Theory]
    [InlineData("Paste\n\n# ------------------------ >8 ------------------------\nBelow", "Later\n\n#13 explains it\nEnd")]
    [InlineData("#12 Fix it\n\n# Heading\nEnd", "Later\n\n#13 explains it\nEnd")]
    [InlineData("#12 Fix it\n\n# Heading\nEnd", "Later\n\n#13 pastes it\n# ------------------------ >8 ------------------------\nEnd")]
    public async Task ContinueRebaseAsync_KeepsTheMessageOfALaterRewordAsItIs(string message, string reworded)
    {
        DivergeWithMessages(message);
        _repository.WriteFile("c.txt", "c\n").Commit(reworded);
        GitCli.Run(_repository.Path, null, "-c", "sequence.editor=sed -i '2s/^pick/reword/'", "rebase", "--interactive", "main").ExitCode.ShouldBe(1);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        Resolve("first\n");

        (await OperationSteps.ContinueAsync(Writer, context, Timeout, Token)).StoppedIn.ShouldBeNull();

        Message("topic~1").ShouldBe(message);
        Message("topic").ShouldBe(reworded);
    }

    [Theory]
    [InlineData("reword")]
    [InlineData("reword nosuch")]
    [InlineData("reword --output=list.txt")]
    [InlineData("merge -c")]
    [InlineData("squash")]
    [InlineData("squash --output=list.txt")]
    public async Task ContinueRebaseAsync_LeavesItToGitToExplainADamagedStep(string step)
    {
        DivergeWithMessages("Mine");
        _repository.WriteFile("c.txt", "c\n").Commit("Later");
        _repository.TryGit("rebase", "main");
        var steps = Path.Combine(_repository.GitDirectory, "rebase-merge", "git-rebase-todo");
        await File.WriteAllTextAsync(steps, step + "\n", Token);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        _repository.Git("checkout", "--quiet", "HEAD", "--", ".");
        _repository.Git("add", "--all");

        var failure = await Should.ThrowAsync<OperationStoppedException>(() => OperationSteps.ContinueAsync(Writer, context, Timeout, Token));

        failure.Output.ShouldContain("git rebase --edit-todo");
        (await File.ReadAllTextAsync(steps, Token)).ShouldBe(step + "\n");
        File.Exists(_repository.FullPath("list.txt")).ShouldBeFalse();
    }

    [Fact]
    public async Task ContinueRebaseAsync_KeepsTheSignOffOfARebaseStartedElsewhere()
    {
        Assert.SkipUnless(InstalledGit.Version >= new GitVersion(2, 45, 3), "Older git loses it at a conflict.");
        DivergeWithMessages("Topic");
        GitCli.Run(_repository.Path, null, "rebase", "--signoff", "main").ExitCode.ShouldBe(1);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        Resolve("first\n");

        (await OperationSteps.ContinueAsync(Writer, context, Timeout, Token)).StoppedIn.ShouldBeNull();

        Message("topic").ShouldBe("Topic\n\nSigned-off-by: Alice Example <alice@example.com>");
    }

    [Theory]
    [InlineData("first\n", "Second Topic Main Base")]
    [InlineData("main\n", "Second Main Base")]
    public async Task ContinueRebaseAsync_DoesNotGiveTheMessageToTheNextCommitThatGitLetsEdit(string resolved, string subjects)
    {
        DivergeWithMessages("Topic");
        _repository.WriteFile("c.txt", "c\n");
        _repository.Commit("Second");
        GitCli.Run(_repository.Path, null, "-c", "sequence.editor=sed -i '2s/^pick/reword/'", "rebase", "--interactive", "main").ExitCode.ShouldBe(1);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        Resolve(resolved);

        (await OperationSteps.ContinueAsync(Writer, context, Timeout, Token)).StoppedIn.ShouldBeNull();

        _repository.Git("log", "--format=%s", "topic").Split('\n').ShouldBe(subjects.Split(' '));
    }

    [Theory]
    [InlineData("default", false)]
    [InlineData("scissors", false)]
    [InlineData("whitespace", false)]
    [InlineData("default", true)]
    public async Task ContinueRebaseAsync_KeepsTheMessagesOfTheCommitsThatFollow(string cleanup, bool committedByHand)
    {
        const string Later = "Later\n\n#13 explains it\n# Heading\nEnd";
        DivergeWithMessages("Topic");
        _repository.WriteFile("c.txt", "c\n");
        _repository.Commit(Later);
        _repository.Git("config", "commit.cleanup", cleanup);
        GitCli.Run(_repository.Path, null, "rebase", "main").ExitCode.ShouldBe(1);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        Resolve("first\n");
        if (committedByHand)
        {
            _repository.Git("commit", "--quiet", "--message", "Topic");
        }

        (await OperationSteps.ContinueAsync(Writer, context, Timeout, Token)).StoppedIn.ShouldBeNull();

        Message("topic~1").ShouldBe("Topic");
        Message("topic").ShouldBe(Later);
    }

    [Theory]
    [InlineData("edit", null)]
    [InlineData("e", "auto")]
    [InlineData("edit", ";")]
    [InlineData("edit", null, "--signoff")]
    public async Task ARebaseThatStopsForAnEdit_KeepsTheMessages(string command, string? commentCharacter, params string[] options)
    {
        Assert.SkipWhen(commentCharacter == "auto" && InstalledGit.Version >= new GitVersion(3, 0, 0), "git 3.0 knows no 'auto'.");
        const string Edited = "#12 Fix it\n\n; Body\n# Heading\nEnd";
        const string Reworded = "Later\n\n#13 explains it\n; note\nEnd";
        var signature = options.Length == 0 ? "" : "\n\nSigned-off-by: Alice Example <alice@example.com>";
        DivergeWithMessages("Topic", Edited);
        _repository.WriteFile("c.txt", "c\n");
        _repository.Commit(Reworded);
        if (commentCharacter is not null)
        {
            _repository.Git("config", "core.commentChar", commentCharacter);
        }

        GitCli.Run(_repository.Path, null, ["-c", $"sequence.editor=sed -i '1s/^pick/{command}/;2s/^pick/reword/'", "rebase", .. options, "--interactive", "topic~2"]).ExitCode.ShouldBe(0);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        _repository.WriteFile("d.txt", "added\n").Git("add", "d.txt");

        (await OperationSteps.ContinueAsync(Writer, context, Timeout, Token)).StoppedIn.ShouldBeNull();

        Message("topic~1").ShouldBe(Edited + signature);
        Message("topic").ShouldBe(Reworded + signature);
        _repository.Git("show", "topic~1:d.txt").ShouldBe("added");
    }

    [Fact]
    public async Task ARebaseThatStopsAtAMerge_KeepsItsMessage()
    {
        const string Merged = "#14 Merge\n\n# Heading\nEnd";
        Diverge("a.txt", "main\n", "a.txt", "topic\n");
        _repository.Git("switch", "--quiet", "--create", "side", "main~1");
        _repository.WriteFile("a.txt", "side\n");
        _repository.Commit("Side");
        _repository.TryGit("merge", "--quiet", "topic").ExitCode.ShouldBe(1);
        _repository.WriteFile("a.txt", "merged\n").Git("add", "a.txt");
        _repository.Git("commit", "--quiet", "--cleanup=verbatim", "--message", Merged);
        GitCli.Run(_repository.Path, null, "rebase", "--rebase-merges", "--force-rebase", "main~1").ExitCode.ShouldBe(1);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        Resolve("merged\n");

        (await OperationSteps.ContinueAsync(Writer, context, Timeout, Token)).StoppedIn.ShouldBeNull();

        Message("side").ShouldBe(Merged);
        _repository.Git("log", "-1", "--format=%P", "side").Split(' ').Length.ShouldBe(2);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARebaseStartedElsewhere_LeavesGitsCommentsOutOfAMessageItCombines(bool skip)
    {
        DivergeWithMessages("Topic");
        foreach (var name in new[] { "Second", "Third" })
        {
            _repository.WriteFile(name + ".txt", name);
            _repository.Commit(name);
        }

        GitCli.Run(_repository.Path, null, "-c", "sequence.editor=sed -i '3s/^pick/squash/'", "rebase", "--interactive", "main").ExitCode.ShouldBe(1);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        if (!skip)
        {
            Resolve("first\n");
        }

        var finished = await (skip ? OperationSteps.SkipAsync(Writer, _backups.Store, context, withoutBackup: false, Timeout, Token) : OperationSteps.ContinueAsync(Writer, context, Timeout, Token));

        finished.StoppedIn.ShouldBeNull();
        Message("topic").ShouldBe("Second\n\nThird");
    }

    /// <summary>The rebase was started with git in another language, which not every git here has.</summary>
    [Fact]
    public async Task SkipRebaseAsync_LeavesTheCommentsOfATranslatedGitOutOfACombinedMessage()
    {
        const string Translated = "Das ist 'eine' Kombination aus ";
        _repository.WriteFile("a.txt", "main\n").Commit("Main");
        _repository.Git("switch", "--quiet", "--create", "topic", _base);
        _repository.WriteFile("c.txt", "c\n").Commit("Second");
        _repository.WriteFile("d.txt", "d\n").Commit("Third");
        _repository.WriteFile("a.txt", "topic\n").Commit("Fourth");
        GitCli.Run(_repository.Path, null, "-c", "sequence.editor=sed -i '2,3s/^pick/squash/'", "rebase", "--interactive", "main").ExitCode.ShouldBe(1);
        _repository.WriteFile("message", Message("HEAD").Replace("This is a combination of ", Translated, StringComparison.Ordinal));
        var translated = _repository.Git("commit-tree", "-p", "HEAD^", "-F", "message", "HEAD^{tree}");
        _repository.Git("update-ref", "--no-deref", "HEAD", translated);
        _repository.DeleteFile("message");
        File.WriteAllText(_repository.FullPath(".git/rebase-merge/amend"), translated + "\n");
        var next = _repository.FullPath(".git/rebase-merge/message-squash");
        File.WriteAllText(next, File.ReadAllText(next).Replace("This is a combination of ", Translated, StringComparison.Ordinal));
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await OperationSteps.SkipAsync(Writer, _backups.Store, context, withoutBackup: false, Timeout, Token)).StoppedIn.ShouldBeNull();

        Message("topic").ShouldBe("Second\n\nThird");
    }

    [Theory]
    [InlineData("default")]
    [InlineData("scissors")]
    public async Task CherryPickAsync_ThatStoppedOffersTheWholeMessage(string cleanup)
    {
        const string Text = "#12 Fix it\n\nBody\n# Heading\nEnd";
        DivergeWithMessages(Text);
        _repository.Git("switch", "--quiet", "main");
        _repository.Git("config", "commit.cleanup", cleanup);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await OperationService.CherryPickAsync(Writer, context, "main", "refs/heads/topic", Timeout, Token)).StoppedIn.ShouldBe(OperationInProgress.CherryPick);

        (await OperationDetails.ReadAsync(context, Token)).Message.ShouldBe(Text);
    }

    [Fact]
    public async Task ContinueRebaseAsync_SaysWhyItStoppedWithoutAConflict()
    {
        Diverge("a.txt", "main\n", "a.txt", "topic\n");
        _repository.Git("switch", "--quiet", "topic");
        _repository.WriteFile("c.txt", "c\n");
        _repository.Commit("Topic second");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        (await OperationService.RebaseAsync(Writer, context, "topic", "refs/heads/main", Timeout, Token)).StoppedIn.ShouldBe(OperationInProgress.Rebase);
        _repository.WriteFile("a.txt", "resolved\n");
        _repository.Git("add", "a.txt");
        _repository.WriteHook("post-commit", "#!/bin/sh\necho 'in the way' > c.txt\n");

        var stopped = await Should.ThrowAsync<OperationStoppedException>(() => OperationSteps.ContinueAsync(Writers.CreateTrusting(), context, Timeout, Token));

        stopped.Operation.ShouldBe(OperationInProgress.Rebase);
        stopped.Output.ShouldContain("c.txt");
        stopped.Output.ShouldNotContain("Rebasing (");
        _repository.DeleteFile(".git/hooks/post-commit").DeleteFile("c.txt");
        (await OperationSteps.ContinueAsync(Writer, context, Timeout, Token)).StoppedIn.ShouldBeNull();
        _repository.Git("log", "--format=%s", "main..topic").ShouldBe("Topic second\nTopic");
    }

    [Fact]
    public async Task MergeAsync_ReportsTheOutputOfAHookThatStoppedIt()
    {
        Diverge("a.txt", "main\n", "b.txt", "topic\n");
        _repository.WriteHook("commit-msg", "#!/bin/sh\necho 'no ticket number' >&2\nexit 1\n");
        var writer = Writers.CreateTrusting();
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var stopped = await Should.ThrowAsync<OperationStoppedException>(() => OperationService.MergeAsync(writer, context, "main", "refs/heads/topic", Timeout, Token));

        stopped.Operation.ShouldBe(OperationInProgress.Merge);
        stopped.Output.ShouldContain("no ticket number");
        await OperationSteps.AbortAsync(writer, _backups.Store, context, withoutBackup: false, Token);
        _repository.Git("status", "--porcelain").ShouldBeEmpty();
    }

    [Theory]
    [InlineData("merge", OperationInProgress.Merge)]
    [InlineData("rebase", OperationInProgress.Rebase)]
    [InlineData("cherry-pick", OperationInProgress.CherryPick)]
    public async Task AnOperationWhoseCommitCannotBeSignedIsStoppedAndCanBeAborted(string command, OperationInProgress operation)
    {
        Diverge("a.txt", "main\n", "b.txt", "topic\n");
        var head = _repository.Git("rev-parse", "HEAD");
        _repository.SignWithAMissingProgram();
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var writer = Writers.CreateTrusting();

        var stopped = await Should.ThrowAsync<OperationStoppedException>(() => command switch
        {
            "merge" => OperationService.MergeAsync(writer, context, "main", "refs/heads/topic", Timeout, Token),
            "rebase" => OperationService.RebaseAsync(writer, context, "main", "refs/heads/topic", Timeout, Token),
            _ => OperationService.CherryPickAsync(writer, context, "main", "refs/heads/topic", Timeout, Token),
        });

        stopped.Operation.ShouldBe(operation);
        SigningFailure.IsIn(stopped.Output).ShouldBeTrue(stopped.Output);

        await OperationSteps.AbortAsync(writer, _backups.Store, context, withoutBackup: false, Token);
        _repository.Git("rev-parse", "main").ShouldBe(head);
        _repository.Git("status", "--porcelain").ShouldBeEmpty();
    }

    [Fact]
    public async Task RevertAsync_SaysThatItsChangesAreStagedWhenTheCommitCannotBeSigned()
    {
        _repository.WriteFile("a.txt", "changed\n");
        var changed = _repository.Commit("Change");
        _repository.SignWithAMissingProgram();
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var notCommitted = await Should.ThrowAsync<RevertNotCommittedException>(() =>
            OperationService.RevertAsync(Writers.CreateTrusting(), context, "main", changed, Timeout, Token));

        SigningFailure.IsIn(notCommitted.Output).ShouldBeTrue(notCommitted.Output);
        _repository.Git("rev-parse", "HEAD").ShouldBe(changed);
        _repository.Git("status", "--porcelain").ShouldBe("M  a.txt");
        await Should.ThrowAsync<GitRefusedException>(() =>
            OperationService.RevertAsync(Writers.CreateTrusting(), context, "main", changed, Timeout, Token));
    }

    [Fact]
    public async Task SkipRebaseCommitAsync_LeavesOutTheStoppedCommit()
    {
        Diverge("a.txt", "main\n", "a.txt", "topic\n");
        _repository.Git("switch", "--quiet", "topic");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        await OperationService.RebaseAsync(Writer, context, "topic", "refs/heads/main", Timeout, Token);

        var outcome = await OperationSteps.SkipAsync(Writer, _backups.Store, context, withoutBackup: false, Timeout, Token);

        outcome.StoppedIn.ShouldBeNull();
        _repository.Git("rev-parse", "topic").ShouldBe(_repository.Git("rev-parse", "main"));
    }

    /// <summary>Three commits of topic that change a.txt, b.txt and a.txt, and any more, picked together on main, where the first one conflicts.</summary>
    private void StopASequence(string command, params (string File, string Message)[] more)
    {
        _repository.Git("switch", "--quiet", "--create", "topic");
        List<string> commits = [];
        foreach (var (file, message) in new[] { ("a.txt", "One\n\n#1 explains it"), ("b.txt", "Two"), ("a.txt", "Three") }.Concat(more))
        {
            _repository.WriteFile(file, message + "\n");
            commits.Add(_repository.Commit(message));
        }

        if (command == "cherry-pick")
        {
            _repository.Git("switch", "--quiet", "main");
        }

        _repository.WriteFile("a.txt", "main\n");
        _repository.Commit("Main");
        _repository.TryGit([command, .. command == "revert" ? new[] { "--no-edit" } : [], .. commits]).ExitCode.ShouldBe(1);
    }

    /// <summary>
    /// main moves the folder lib to app, except for lib/b, which topic moves too. The merge of older git takes lib/in/d for
    /// the file of topic then, and replaces it. The branch other has a commit that brings lib/b back.
    /// </summary>
    private void MoveAFolderOnBothSides()
    {
        foreach (var file in (string[])["lib/a", "lib/b", "lib/c"])
        {
            _repository.WriteFile(file, string.Concat(Enumerable.Range(1, 9).Select(line => $"{file} {line}\n")));
        }

        _repository.Commit("Folder");
        _repository.Git("switch", "--quiet", "--create", "topic");
        Move("lib/b", "app/in/d");
        _repository.Commit("Topic");
        _repository.Git("switch", "--quiet", "--create", "back");
        Move("app/in/d", "lib/b");
        _repository.Commit("Back");
        _repository.Git("switch", "--quiet", "main");
        Move("lib/a", "app/a");
        Move("lib/c", "app/c");
        Move("lib/b", "lib/in/d");
        _repository.Commit("Moved");

        void Move(string from, string to)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_repository.FullPath(to))!);
            _repository.Git("mv", from, to);
        }
    }

    [Theory]
    [InlineData("cherry-pick")]
    [InlineData("revert")]
    [InlineData("merge")]
    [InlineData("merge", "branch.main.mergeOptions", "--no-ff")]
    [InlineData("merge", "pull.twohead", "recursive")]
    public async Task ALocalChangeOfAMovedFile_IsNotReplaced(string operation, string? setting = null, string? value = null)
    {
        var writer = Writers.CreateTrusting();
        MoveAFolderOnBothSides();
        if (setting is not null)
        {
            _repository.Git("config", setting, value!);
        }

        _repository.WriteFile("lib/in/d", "only copy\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        Task StartAsync() => operation switch
        {
            "merge" => OperationService.MergeAsync(writer, context, "main", "refs/heads/topic", Timeout, Token),
            "cherry-pick" => OperationService.CherryPickAsync(writer, context, "main", _repository.Git("rev-parse", "topic"), Timeout, Token),
            _ => OperationService.RevertAsync(writer, context, "main", _repository.Git("rev-parse", "back"), Timeout, Token),
        };

        if (setting == "branch.main.mergeOptions" && context.Capabilities.MergeKeepsLocalChanges)
        {
            // Options may choose a strategy that takes nothing of the other side, so it is left to git.
            await StartAsync();
            File.ReadAllText(_repository.FullPath("lib/in/d")).ShouldBe("only copy\n");
            return;
        }

        (await Should.ThrowAsync<LocalChangesInTheWayException>(StartAsync)).Paths.ShouldBe(["lib/in/d"]);

        File.ReadAllText(_repository.FullPath("lib/in/d")).ShouldBe("only copy\n");
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();

        _repository.Git("restore", "lib/in/d");
        _repository.WriteFile("b.txt", "only copy\n");
        await StartAsync();

        File.ReadAllText(_repository.FullPath("b.txt")).ShouldBe("only copy\n");
    }

    /// <summary>Both sides have a file of that name elsewhere, or a file was only added next to a renamed one. git does not touch the changed file then.</summary>
    [Theory]
    [InlineData("merge", false)]
    [InlineData("merge", false, "recursive")]
    [InlineData("merge", true)]
    [InlineData("cherry-pick", false)]
    [InlineData("cherry-pick", false, "recursive")]
    [InlineData("cherry-pick", true)]
    [InlineData("revert", false)]
    [InlineData("revert", true)]
    public async Task ALocalChangeOfAFileThatNoRenameConcerns_DoesNotStopIt(string operation, bool isNew, string? strategy = null)
    {
        var writer = Writers.CreateTrusting();
        if (strategy is not null)
        {
            _repository.Git("config", "pull.twohead", strategy);
        }

        var dates = string.Concat(Enumerable.Range(1, 9).Select(line => $"date {line}\n"));
        _repository.WriteFile("src/app/index.ts", "index\n").WriteFile("src/util/dates.ts", dates).Commit("Base");
        _repository.Git("switch", "--quiet", "--create", "side");
        if (isNew)
        {
            _repository.WriteFile("src/util/dates.ts", dates + "more\n");
        }
        else
        {
            _repository.WriteFile("src/cart/index.ts", "cart\n");
        }

        _repository.Commit("Side");
        _repository.Git("switch", "--quiet", "--create", "back");
        _repository.Git("revert", "--no-edit", "HEAD");
        _repository.Git("switch", "--quiet", "main");
        _repository.Git("mv", "src/util/dates.ts", "src/util/time.ts");
        _repository.WriteFile("src/app/index.ts", "index of main\n").WriteFile("src/basket.ts", "basket\n").Commit("Main");
        if (operation == "revert" && !isNew)
        {
            _repository.WriteFile("src/cart/index.ts", "cart\n").Commit("Cart");
        }

        var file = isNew ? "src/basket.ts" : "src/app/index.ts";
        _repository.WriteFile(file, "only copy\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        Task StartAsync() => operation switch
        {
            "merge" => OperationService.MergeAsync(writer, context, "main", "refs/heads/side", Timeout, Token),
            "cherry-pick" => OperationService.CherryPickAsync(writer, context, "main", _repository.Git("rev-parse", "side"), Timeout, Token),
            _ => OperationService.RevertAsync(writer, context, "main", _repository.Git("rev-parse", isNew ? "back" : "side"), Timeout, Token),
        };

        if (isNew && !context.Capabilities.MergeKeepsLocalChanges)
        {
            // Older git replaces a renamed file, and only git knows which one that is.
            (await Should.ThrowAsync<LocalChangesInTheWayException>(StartAsync)).Paths.ShouldBe([file]);
        }
        else
        {
            await StartAsync();
            (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
            File.Exists(_repository.FullPath("src/cart/index.ts")).ShouldBe(!isNew && operation != "revert");
            File.ReadAllText(_repository.FullPath("src/util/time.ts")).ShouldBe(isNew ? dates + "more\n" : dates);
        }

        File.ReadAllText(_repository.FullPath(file)).ShouldBe("only copy\n");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALocalChangeOfAFileThatALaterCommitMoves_IsNotReplaced(bool skips)
    {
        var writer = Writers.CreateTrusting();
        _repository.Git("config", "pull.twohead", "recursive");
        MoveAFolderOnBothSides();
        _repository.Git("switch", "--quiet", "--create", "sequence", "main~1");
        _repository.WriteFile("a.txt", "topic\n").Commit("One");
        _repository.Git("cherry-pick", "topic");
        _repository.WriteFile("a.txt", "topic 2\n").Git("commit", "--quiet", "--all", "--amend", "--no-edit");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("a.txt", "main\n").Commit("Main");
        _repository.TryGit("cherry-pick", "sequence~1", "sequence").ExitCode.ShouldBe(1);
        _repository.WriteFile("lib/in/d", "only copy\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        if (!skips)
        {
            Resolve("both\n");
            await OperationSteps.CommitAsync(writer, context, "main", "One", Timeout, Token);
        }

        Task<OperationOutcome> StepAsync() => skips
            ? OperationSteps.SkipAsync(writer, _backups.Store, context, withoutBackup: false, Timeout, Token)
            : OperationSteps.ContinueAsync(writer, context, Timeout, Token);

        (await Should.ThrowAsync<LocalChangesInTheWayException>(StepAsync)).Paths.ShouldBe(["lib/in/d"]);

        File.ReadAllText(_repository.FullPath("lib/in/d")).ShouldBe("only copy\n");
        _repository.Git("restore", "lib/in/d");

        // Only the file with the conflict of the skipped commit is changed now, which git resets. The next commit changes it too.
        (await StepAsync()).StoppedIn.ShouldBe(OperationInProgress.CherryPick);
    }

    /// <summary>git leaves the folder of a submodule alone, whatever its commit is.</summary>
    [Fact]
    public async Task ContinueAsync_AppliesTheNewCommitOfASubmoduleThatIsAtAnotherOne()
    {
        using var library = TestRepository.Create();
        library.WriteFile("lib.txt", "one\n").Commit("Library");
        var first = library.Git("rev-parse", "HEAD");
        library.WriteFile("lib.txt", "two\n").Commit("Two");
        _repository.Git("config", "pull.twohead", "recursive");
        _repository.Git("-c", "protocol.file.allow=always", "submodule", "add", "--quiet", library.Path, "lib");
        var second = _repository.Git("-C", "lib", "rev-parse", "HEAD");
        _repository.Git("-C", "lib", "checkout", "--quiet", first);
        _repository.Commit("Add a library");
        _repository.Git("switch", "--quiet", "--create", "bump");
        _repository.WriteFile("a.txt", "topic\n").Commit("One");
        _repository.Git("update-index", "--cacheinfo", $"160000,{second},lib");
        _repository.Git("commit", "--quiet", "--message", "Two");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("a.txt", "main\n").Commit("Main");
        _repository.TryGit("cherry-pick", "bump~1", "bump").ExitCode.ShouldBe(1);
        GitCli.Expect(_repository.FullPath("lib"), null, "commit", "--quiet", "--allow-empty", "--message", "Mine");
        var mine = _repository.Git("-C", "lib", "rev-parse", "HEAD");
        var writer = Writers.CreateTrusting();
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        Resolve("both\n");
        await OperationSteps.CommitAsync(writer, context, "main", "One", Timeout, Token);

        (await OperationSteps.ContinueAsync(writer, context, Timeout, Token)).StoppedIn.ShouldBeNull();

        _repository.Git("rev-parse", "HEAD:lib").ShouldBe(second);
        _repository.Git("-C", "lib", "rev-parse", "HEAD").ShouldBe(mine);
    }

    [Fact]
    public async Task ContinueAsync_AppliesTheRemainingCommitsOfACherryPick()
    {
        StopASequence("cherry-pick");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        Task<OperationDetails> DetailsAsync() => OperationDetails.ReadAsync(context, Token);

        var details = await DetailsAsync();
        details.Incoming.ShouldBe(_repository.Git("rev-parse", "topic~2"));
        details.Remaining.ShouldBe(2);
        var head = _repository.Git("rev-parse", "HEAD");
        details.HeadWhenStopped.ShouldBe(head);
        await Should.ThrowAsync<ConflictsUnresolvedException>(() => OperationSteps.ContinueAsync(Writer, context, Timeout, Token));

        Resolve("both\n");
        await Should.ThrowAsync<CommitPendingException>(() => OperationSteps.ContinueAsync(Writer, context, Timeout, Token));

        await OperationSteps.CommitAsync(Writer, context, "main", details.Message!, Timeout, Token);
        (await DetailsAsync()).ShouldBe(new OperationDetails(OperationInProgress.CherryPick, null, null, null, null, null, null, null, 2, head));

        (await OperationSteps.ContinueAsync(Writer, context, Timeout, Token)).StoppedIn.ShouldBe(OperationInProgress.CherryPick);

        details = await DetailsAsync();
        details.Incoming.ShouldBe(_repository.Git("rev-parse", "topic"));
        details.Remaining.ShouldBe(0);
        Resolve("all\n");
        await OperationSteps.CommitAsync(Writer, context, "main", details.Message!, Timeout, Token);

        (await DetailsAsync()).Operation.ShouldBeNull();
        _repository.Git("log", "-4", "--format=%s").ShouldBe("Three\nTwo\nOne\nMain");
        Message("HEAD~2").ShouldBe("One\n\n#1 explains it");
    }

    [Theory]
    [InlineData("cherry-pick", OperationInProgress.CherryPick)]
    [InlineData("revert", OperationInProgress.Revert)]
    public async Task SkipAsync_LeavesOutACommitOfSeveral_AndAbortTakesTheOthersBack(string command, OperationInProgress operation)
    {
        _repository.Git("config", "revert.reference", "true");
        StopASequence(command);
        var main = _repository.Git("rev-parse", "HEAD");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await OperationSteps.SkipAsync(Writer, _backups.Store, context, withoutBackup: false, Timeout, Token)).StoppedIn.ShouldBe(operation);

        _repository.Git("log", "-2", "--format=%s").ShouldBe(command == "revert" ? "Revert \"Two\"\nMain" : "Two\nMain");
        (await OperationDetails.ReadAsync(context, Token)).Remaining.ShouldBe(0);

        await OperationSteps.AbortAsync(Writer, _backups.Store, context, withoutBackup: false, Token);

        _repository.Git("rev-parse", "HEAD").ShouldBe(main);
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
    }

    [Theory]
    [InlineData("rebase")]
    [InlineData("cherry-pick")]
    [InlineData("revert")]
    public async Task AStep_DoesNothingWhenTheOperationIsAtAnotherCommitThanTheUserSaw(string command)
    {
        if (command == "rebase")
        {
            DivergeWithMessages("One", "Two", "Three");
            _repository.TryGit("rebase", "main").ExitCode.ShouldBe(1);
        }
        else
        {
            StopASequence(command);
        }

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var seen = await OperationSteps.SeenAsync(context, Token);
        seen.StoppedAt.ShouldNotBeNull();

        await OperationService.SkipAsync(Writer, _temp, _backups.Store, context, seen, withoutBackup: false, Timeout, Token);

        var next = await OperationDetails.ReadAsync(context, Token);
        (next.StoppedAt ?? next.Incoming).ShouldNotBe(seen.StoppedAt);
        await RefuseStepsAsync(context, seen);
        await RefuseStepsAsync(context, seen with { StoppedAt = null });
        (await OperationDetails.ReadAsync(context, Token)).ShouldBe(next);
    }

    [Fact]
    public async Task AStepOfAMergeThatIsOver_DoesNothingToTheRebaseAfterIt()
    {
        Diverge("a.txt", "main\n", "a.txt", "topic\n");
        _repository.TryGit("merge", "topic").ExitCode.ShouldBe(1);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var seen = await OperationSteps.SeenAsync(context, Token);
        seen.Kind.ShouldBe(OperationInProgress.Merge);
        _repository.Git("merge", "--abort");
        _repository.TryGit("rebase", "topic").ExitCode.ShouldBe(1);
        _repository.WriteFile("a.txt", "resolved\n").Git("add", "a.txt");
        var rebase = await OperationDetails.ReadAsync(context, Token);

        var moved = await RefuseStepsAsync(context, seen);

        moved.Message.ShouldBe("Nothing was done: the merge is over, and a rebase is in progress now.");
        (await OperationDetails.ReadAsync(context, Token)).ShouldBe(rebase);
        _repository.Git("show", ":a.txt").ShouldBe("resolved");
    }

    [Fact]
    public async Task ACommit_EndsOnlyTheOperationTheUserSaw()
    {
        _repository.WriteFile("base.txt", "base\n").Commit("Base");
        foreach (var side in (string[])["one", "two"])
        {
            _repository.Git("switch", "--quiet", "--create", side, "main");
            _repository.WriteFile($"{side}.txt", "side\n").Commit(side);
        }

        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("mine.txt", "mine\n").Git("add", "mine.txt");
        var head = _repository.Git("rev-parse", "HEAD");
        var one = new SeenOperation(OperationInProgress.Merge, _repository.Git("rev-parse", "one"));
        var two = one with { StoppedAt = _repository.Git("rev-parse", "two") };
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await RefuseCommitAsync(one)).ShouldBe("Nothing was done: the merge is over.");
        _repository.Git("commit", "--quiet", "--message", "Mine");
        _repository.Git("merge", "--no-commit", "--no-ff", "one");
        (await RefuseCommitAsync(null)).ShouldBe("Nothing was done: a merge is in progress now, which had not started yet. Look at its changes first.");
        (await RefuseCommitAsync(one with { Kind = OperationInProgress.Revert })).ShouldBe("Nothing was done: the revert is over, and a merge is in progress now.");
        (await RefuseCommitAsync(two)).ShouldBe("Nothing was done: the merge has moved on since. Look at the commit it stopped at now first.");
        _repository.Git("rev-parse", "HEAD^").ShouldBe(head);

        await CommitAsync(one);

        _repository.Git("rev-parse", "HEAD^2").ShouldBe(one.StoppedAt);

        Task<CommitResult> CommitAsync(SeenOperation? seen) => CommitService.CommitAsync(Writer, context, "main", seen, "Mine", amends: null, Timeout, Token);
        async Task<string> RefuseCommitAsync(SeenOperation? seen) => (await Should.ThrowAsync<OperationMovedOnException>(() => CommitAsync(seen))).Message;
    }

    private async Task<OperationMovedOnException> RefuseStepsAsync(RepositoryContext context, SeenOperation seen)
    {
        await Should.ThrowAsync<OperationMovedOnException>(() => OperationService.SkipAsync(Writer, _temp, _backups.Store, context, seen, withoutBackup: false, Timeout, Token));
        await Should.ThrowAsync<OperationMovedOnException>(() => OperationService.ContinueAsync(Writer, _temp, context, seen, Timeout, Token));
        return await Should.ThrowAsync<OperationMovedOnException>(() => OperationService.AbortAsync(Writer, _backups.Store, context, seen, withoutBackup: false, Token));
    }

    [Theory]
    [InlineData("rebase", true)]
    [InlineData("rebase", false)]
    [InlineData("cherry-pick", true)]
    [InlineData("cherry-pick", false)]
    [InlineData("revert", true)]
    [InlineData("revert", false)]
    [InlineData("merge", false)]
    public async Task SkipAndAbort_AreRefusedWhileAnotherProgramHoldsAFile(string command, bool skip)
    {
        _repository.WriteFile("dir/a.txt", "base\n").Commit("Folder");
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.WriteFile("dir/a.txt", "topic\n").Commit("Topic");
        var topic = _repository.Git("rev-parse", "HEAD");
        _repository.WriteFile("dir/a.txt", "again\n").Commit("Again");
        if (command != "revert")
        {
            _repository.Git("switch", "--quiet", "main");
            _repository.WriteFile("dir/a.txt", "main\n").Commit("Main");
        }

        _repository.TryGit(command, command == "rebase" ? "topic" : topic).ExitCode.ShouldBe(1);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = await OperationDetails.ReadAsync(context, Token);
        var status = _repository.Git("status", "--porcelain=v2");
        Task LeaveAsync() => skip
            ? OperationSteps.SkipAsync(Writer, _backups.Store, context, withoutBackup: false, Timeout, Token)
            : OperationSteps.AbortAsync(Writer, _backups.Store, context, withoutBackup: false, Token);

        using (HeldFile.Hold(_repository.FullPath("dir/a.txt")))
        {
            await Should.ThrowAsync<FilesHeldException>(LeaveAsync);
        }

        (await OperationDetails.ReadAsync(context, Token)).ShouldBe(before);
        _repository.Git("status", "--porcelain=v2").ShouldBe(status);
        await LeaveAsync();
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
    }

    [Theory]
    [InlineData("cherry-pick", OperationInProgress.CherryPick)]
    [InlineData("revert", OperationInProgress.Revert)]
    public async Task AbortAsync_TakesTheOthersBackWhenTheCommitWasLeftOutElsewhere(string command, OperationInProgress operation)
    {
        StopASequence(command, ("c.txt", "Four"));
        var main = _repository.Git("rev-parse", "HEAD");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        await OperationSteps.SkipAsync(Writer, _backups.Store, context, withoutBackup: false, Timeout, Token);
        var stopped = _repository.Git("rev-parse", "HEAD");
        _repository.Git("reset", "--quiet", "--hard");

        var details = await OperationDetails.ReadAsync(context, Token);

        details.Operation.ShouldBe(operation);
        details.Incoming.ShouldBeNull();
        details.HeadWhenStopped.ShouldBe(stopped);
        stopped.ShouldNotBe(main);

        await OperationSteps.AbortAsync(Writer, _backups.Store, context, withoutBackup: false, Token);

        _repository.Git("rev-parse", "HEAD").ShouldBe(main);
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
    }

    [Theory]
    [InlineData("cherry-pick", OperationInProgress.CherryPick)]
    [InlineData("revert", OperationInProgress.Revert)]
    [InlineData("rebase", OperationInProgress.Rebase)]
    [InlineData("merge", OperationInProgress.Merge)]
    public async Task AStoppedOperationIsSeenInALinkedWorktreeWithTheReftableFormat(string command, OperationInProgress operation)
    {
        Assert.SkipUnless(InstalledGit.Version >= new GitVersion(2, 45, 0), "Older git has no reftable format.");
        using var main = TestRepository.Create();
        TestDirectory.Delete(main.GitDirectory);
        main.Git("init", "--quiet", "--ref-format=reftable", "--initial-branch=main");
        main.WriteFile("a.txt", "one\n").Commit("One");
        main.Git("switch", "--quiet", "--create", "topic");
        main.WriteFile("a.txt", "topic\n");
        var topic = main.Commit("Topic");
        main.Git("switch", "--quiet", "main");
        main.WriteFile("a.txt", "main\n");
        var last = main.Commit("Main");
        var linked = Path.Combine(main.Path, "linked");
        main.Git("worktree", "add", "--quiet", "--detach", linked, command == "rebase" ? topic : last);
        await using var context = await Infrastructure.Repositories.OpenAsync(linked);
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();

        var other = command switch { "rebase" => last, "revert" => "HEAD~1", _ => topic };
        GitCli.Run(linked, null, command, other).ExitCode.ShouldBe(1);

        var details = await OperationDetails.ReadAsync(context, Token);
        details.Operation.ShouldBe(operation);
        (details.Incoming ?? details.StoppedAt).ShouldBe(command == "revert" ? main.Git("rev-parse", "main~1") : topic);
        (await StatusService.GetStatusAsync(context, Token)).Operation.ShouldBe(operation);

        await OperationSteps.AbortAsync(Writer, _backups.Store, context, withoutBackup: false, Token);

        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
    }

    [Fact]
    public async Task DetectOperationAsync_WithTheReftableFormat_TakesNoBranchForAnOperationAndMissesNoneThatGitCannotRead()
    {
        Assert.SkipUnless(InstalledGit.Version >= new GitVersion(2, 45, 0), "Older git has no reftable format.");
        using var repository = TestRepository.Create();
        TestDirectory.Delete(repository.GitDirectory);
        repository.Git("init", "--quiet", "--ref-format=reftable", "--initial-branch=main");
        repository.WriteFile("a.txt", "one\n").Commit("One");
        repository.Git("branch", "REVERT_HEAD");
        repository.Git("switch", "--quiet", "--create", "topic");
        repository.WriteFile("a.txt", "topic\n");
        var topic = repository.Commit("Topic");
        repository.Git("switch", "--quiet", "main");
        repository.WriteFile("a.txt", "main\n").Commit("Main");
        await using var context = await Infrastructure.Repositories.OpenAsync(repository.Path);
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
        repository.TryGit("cherry-pick", "topic").ExitCode.ShouldBe(1);

        repository.DamageObject(topic, ObjectDamage.Deleted);

        (await StatusService.DetectOperationAsync(context, Token)).ShouldBe(OperationInProgress.CherryPick);
        (await OperationDetails.ReadAsync(context, Token)).Incoming.ShouldBe(topic);
    }

    [Fact]
    public async Task AbortAsync_AfterACommitOfSeveralKeepsTheCommit()
    {
        StopASequence("revert");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        Resolve("both\n");
        var commit = await OperationSteps.CommitAsync(Writer, context, "topic", "Revert One", Timeout, Token);
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBe(OperationInProgress.Revert);

        await OperationSteps.AbortAsync(Writer, _backups.Store, context, withoutBackup: false, Token);

        _repository.Git("rev-parse", "HEAD").ShouldBe(commit.Id);
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
    }

    [Fact]
    public async Task CherryPickAsync_AndRevertAsync_ChangeNothingWithoutAnIdentity()
    {
        Diverge("a.txt", "main\n", "b.txt", "topic\n");
        _repository.Git("config", "--unset", "user.name");
        _repository.Git("config", "--unset", "user.email");
        _repository.Git("config", "user.useConfigOnly", "true");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<IdentityMissingException>(() => OperationService.CherryPickAsync(Writer, context, "main", _repository.Git("rev-parse", "topic"), Timeout, Token));
        await Should.ThrowAsync<IdentityMissingException>(() => OperationService.RevertAsync(Writer, context, "main", _repository.Git("rev-parse", "HEAD"), Timeout, Token));

        _repository.Git("status", "--porcelain=v2").ShouldBeEmpty();
    }

    [Fact]
    public async Task RebaseAsync_IsNotStartedWithoutAnIdentity()
    {
        Assert.SkipWhen(InstalledGit.Version < new GitVersion(2, 32, 0), "Older git also reads the settings of the user who runs the tests.");
        Diverge("a.txt", "main\n", "b.txt", "topic\n");
        _repository.Git("branch", "behind", "main~1");
        _repository.Git("config", "--unset", "user.name");
        _repository.Git("config", "--unset", "user.email");
        _repository.Git("config", "user.useConfigOnly", "true");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<IdentityMissingException>(() => OperationService.RebaseAsync(Writer, context, "main", "refs/heads/topic", Timeout, Token));

        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
        _repository.Git("branch", "--show-current").ShouldBe("main");
        _repository.Git("switch", "--quiet", "behind");

        await OperationService.RebaseAsync(Writer, context, "behind", "refs/heads/topic", Timeout, Token);

        _repository.Git("rev-parse", "behind").ShouldBe(_repository.Git("rev-parse", "topic"));
    }

    [Fact]
    public async Task StartingRefusesUnknownRevisionsAndAbortNeedsAnOperation()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<ArgumentException>(() => OperationService.MergeAsync(Writer, context, "main", "refs/heads/missing", Timeout, Token));
        await Should.ThrowAsync<ArgumentException>(() => OperationService.MergeAsync(Writer, context, "main", "--abort", Timeout, Token));
        await Should.ThrowAsync<NoOperationInProgressException>(() => OperationSteps.AbortAsync(Writer, _backups.Store, context, withoutBackup: false, Token));
        _repository.Git("bisect", "start");
        await Should.ThrowAsync<NoOperationInProgressException>(() => OperationSteps.AbortAsync(Writer, _backups.Store, context, withoutBackup: false, Token));
        _repository.Git("rev-parse", "HEAD").ShouldBe(_base);
    }

    [Theory]
    [InlineData("merge", "topic")]
    [InlineData("rebase", "topic")]
    [InlineData("cherry-pick", "topic")]
    [InlineData("revert", "topic")]
    [InlineData("merge", null)]
    [InlineData("rebase", null)]
    public async Task Operations_ChangeNothingWhenTheBranchTheUserSawIsNotCheckedOutAnyMore(string operation, string? current)
    {
        Diverge("a.txt", "main\n", "b.txt", "topic\n");
        _repository.Git("switch", "--quiet", "--create", "other", _base);
        _repository.WriteFile("c.txt", "c\n");
        var other = _repository.Commit("Other");
        _repository.Git(["switch", "--quiet", .. current is null ? ["--detach", "main"] : new[] { current }]);
        var before = _repository.Git("rev-parse", "HEAD");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var changed = await Should.ThrowAsync<BranchChangedException>(() => operation switch
        {
            "merge" => OperationService.MergeAsync(Writer, context, "main", "refs/heads/other", Timeout, Token),
            "rebase" => OperationService.RebaseAsync(Writer, context, "main", "refs/heads/other", Timeout, Token),
            "cherry-pick" => OperationService.CherryPickAsync(Writer, context, "main", other, Timeout, Token),
            _ => OperationService.RevertAsync(Writer, context, "main", before, Timeout, Token),
        });

        changed.Message.ShouldContain(current is null ? "no branch is checked out" : $"'{current}' is checked out");
        _repository.Git("rev-parse", "HEAD").ShouldBe(before);
        _repository.Git("status", "--porcelain").ShouldBeEmpty();
    }

    [Fact]
    public async Task MergeAsync_StartsABranchWithoutCommits()
    {
        _repository.Git("switch", "--quiet", "--orphan", "empty");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await OperationService.MergeAsync(Writer, context, "empty", "refs/heads/main", Timeout, Token)).StoppedIn.ShouldBeNull();

        _repository.Git("rev-parse", "refs/heads/empty").ShouldBe(_base);
    }

}
