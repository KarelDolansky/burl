using System.Text;
using Burl.Core.Committing;
using Burl.Core.Operations;
using Burl.Core.Repositories;
using Burl.Core.Storage;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Trust;
using Burl.Core.Writing;
using Burl.Testing;
using NSubstitute;

namespace Burl.Core.Tests.Operations;

public sealed class HistoryEditServiceTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);
    private readonly SessionTempDirectory _temp = new();
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly string _one;
    private readonly string _two;
    private readonly string _three;
    private readonly string _four;

    public HistoryEditServiceTests()
    {
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        _one = CommitFile("1.txt", "One");
        _two = CommitFile("2.txt", "Two\n\nBody of two");
        _three = CommitFile("3.txt", "Three");
        _four = CommitFile("4.txt", "Four");
    }

    public void Dispose()
    {
        _temp.Dispose();
        _repository.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RepositoryWriter Writer => Writers.Create();

    private string CommitFile(string path, string message, string content = "x\n")
    {
        _repository.WriteFile(path, content);
        return _repository.Commit(message);
    }

    private static HistoryEditStep Keep(string commit, string? message = null) => new(commit, HistoryEditAction.Keep, message);

    private static HistoryEditStep Squash(string commit) => new(commit, HistoryEditAction.Squash, null);

    private static HistoryEditStep Drop(string commit) => new(commit, HistoryEditAction.Drop, null);

    private async Task<OperationOutcome> EditAsync(IReadOnlyList<HistoryEditStep> steps, bool evenIfPublished = false, string? head = null, bool trusted = false)
    {
        var writer = trusted ? Writers.CreateTrusting() : Writers.Create();
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        return await HistoryEditService.EditAsync(writer, _temp, context, new HistoryEdit("main", head ?? _four, steps, evenIfPublished), Timeout, Token);
    }

    private string[] Subjects() => _repository.Git("log", "--format=%s").Split('\n');

    private string Head() => _repository.Git("rev-parse", "HEAD");

    [Fact]
    public async Task ReadAsync_ListsTheCommitsBackToTheOneAskedFor()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var history = await HistoryEditService.ReadAsync(context, _two, Token);

        history.Head.ShouldBe(_four);
        history.Commits.Select(commit => commit.Id).ShouldBe([_four, _three, _two]);
        history.Commits[2].Message.ShouldBe("Two\n\nBody of two");
        history.Commits[2].AuthorName.ShouldBe(_repository.Git("log", "-1", "--format=%an", _two));
        history.Commits[2].AuthorDate.ShouldBe(DateTimeOffset.Parse(_repository.Git("log", "-1", "--format=%aI", _two), System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task ReadAsync_StopsAtAMergeAndRefusesACommitOfAnotherBranch()
    {
        _repository.Git("switch", "--quiet", "--create", "topic", _three);
        var topic = CommitFile("topic.txt", "Topic");
        _repository.Git("switch", "--quiet", "main");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        await Should.ThrowAsync<HistoryNotEditableException>(() => HistoryEditService.ReadAsync(context, topic, Token));

        _repository.Git("merge", "--quiet", "--no-edit", "topic");
        var merge = Head();
        var last = CommitFile("last.txt", "Last");

        (await HistoryEditService.ReadAsync(context, last, Token)).Commits.Count.ShouldBe(1);
        await Should.ThrowAsync<HistoryNotEditableException>(() => HistoryEditService.ReadAsync(context, merge, Token));
        (await Should.ThrowAsync<HistoryNotEditableException>(() => HistoryEditService.ReadAsync(context, _four, Token))).Message.ShouldContain(merge[..7]);
        await Should.ThrowAsync<ArgumentException>(() => HistoryEditService.ReadAsync(context, "HEAD", Token));
    }

    [Fact]
    public async Task EditAsync_ReordersAndDropsAndKeepsTheUnchangedStart()
    {
        (await EditAsync([Keep(_one), Keep(_four), Drop(_two), Keep(_three)])).StoppedIn.ShouldBeNull();

        Subjects().ShouldBe(["Three", "Four", "One"]);
        _repository.Git("rev-parse", "HEAD~2").ShouldBe(_one);
        _repository.Git("ls-files").Split('\n').ShouldBe(["1.txt", "3.txt", "4.txt"]);
        _repository.Git("symbolic-ref", "HEAD").ShouldBe("refs/heads/main");
    }

    [Fact]
    public async Task EditAsync_ChangesAMessageAndKeepsItVerbatim()
    {
        const string Message = "Změna\n\n# not a comment\n  indented";

        await EditAsync([Keep(_two, Message.Replace("\n", "\r\n", StringComparison.Ordinal)), Keep(_three), Keep(_four)]);

        _repository.Git("log", "-1", "--format=%B", "HEAD~2").TrimEnd().ShouldBe(Message);
        _repository.Git("rev-parse", "HEAD^{tree}").ShouldBe(_repository.Git("rev-parse", _four + "^{tree}"));
        _repository.Git("log", "-1", "--format=%an <%ae> %aI", "HEAD~2").ShouldBe(_repository.Git("log", "-1", "--format=%an <%ae> %aI", _two));
    }

    [Fact]
    public async Task EditAsync_SquashesIntoTheCommitBeforeWithItsMessageOrANewOne()
    {
        await EditAsync([Keep(_one), Squash(_two), Keep(_three, "Three and four"), Squash(_four)]);

        Subjects().ShouldBe(["Three and four", "One"]);
        _repository.Git("show", "--format=", "--name-only", "HEAD").Split('\n').ShouldBe(["3.txt", "4.txt"]);
        _repository.Git("log", "-1", "--format=%B", "HEAD~1").TrimEnd().ShouldBe("One");
    }

    [Fact]
    public async Task EditAsync_SquashesIntoAKeptCommitOverADroppedOne()
    {
        (await EditAsync([Keep(_one), Keep(_two), Drop(_three), Squash(_four)])).StoppedIn.ShouldBeNull();

        Subjects().ShouldBe(["Two", "One"]);
        _repository.Git("show", "--format=", "--name-only", "HEAD").Split('\n').ShouldBe(["2.txt", "4.txt"]);
    }

    [Fact]
    public async Task EditAsync_SquashesIntoACommitThatBecameEmpty()
    {
        _repository.Git("revert", "--no-edit", _four);
        var revert = Head();
        var six = CommitFile("6.txt", "Six");

        (await EditAsync([Drop(_four), Keep(revert), Squash(six)], head: six)).StoppedIn.ShouldBeNull();

        Subjects().ShouldBe(["Revert \"Four\"", "Three", "Two", "One"]);
        _repository.Git("rev-parse", "HEAD~1").ShouldBe(_three);
        _repository.Git("show", "--format=", "--name-only", "HEAD").ShouldBe("6.txt");
    }

    [Fact]
    public async Task EditAsync_ChangesTheMessageOfACommitThatBecameEmpty()
    {
        _repository.Git("revert", "--no-edit", _four);
        var revert = Head();

        (await EditAsync([Drop(_four), Keep(revert, "Nothing")], head: revert)).StoppedIn.ShouldBeNull();

        Subjects().ShouldBe(["Nothing", "Three", "Two", "One"]);
        _repository.Git("rev-parse", "HEAD~1").ShouldBe(_three);
    }

    [Fact]
    public async Task EditAsync_StopsWhereASquashLeavesNoChangesAndTheRebaseContinues()
    {
        _repository.Git("revert", "--no-edit", _four);
        var revert = Head();
        var six = CommitFile("6.txt", "Six");

        (await Should.ThrowAsync<OperationStoppedException>(() => EditAsync([Keep(_four), Squash(revert), Keep(six)], head: six))).Operation.ShouldBe(OperationInProgress.Rebase);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        (await OperationSteps.ContinueAsync(Writer, context, Timeout, Token)).StoppedIn.ShouldBeNull();

        Subjects().ShouldBe(["Six", "Four", "Three", "Two", "One"]);
        _repository.Git("rev-parse", "HEAD~1^{tree}").ShouldBe(_repository.Git("rev-parse", _three + "^{tree}"));
    }

    [Theory]
    [InlineData("amend! One\n\nBody")]
    [InlineData("amend! One")]
    [InlineData("fixup! One\n\nBody")]
    [InlineData("squash! One\n\nBody")]
    public async Task EditAsync_KeepsAMessageThatLooksLikeAnInstructionToGit(string message)
    {
        await EditAsync([Keep(_three, message), Keep(_four)]);

        _repository.Git("log", "-1", "--format=%B", "HEAD~1").TrimEnd().ShouldBe(message);
    }

    [Fact]
    public async Task EditAsync_StopsAtAConflictAndTheRebaseContinues()
    {
        var five = CommitFile("4.txt", "Five", "five\n");

        (await EditAsync([Keep(five, "#5 first"), Keep(_four)], head: five)).StoppedIn.ShouldBe(OperationInProgress.Rebase);

        _repository.WriteFile("4.txt", "five\n");
        _repository.Git("add", "4.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var outcome = await OperationSteps.ContinueAsync(Writer, context, Timeout, Token);
        if (outcome.StoppedIn is not null)
        {
            _repository.WriteFile("4.txt", "x\n");
            _repository.Git("add", "4.txt");
            outcome = await OperationSteps.ContinueAsync(Writer, context, Timeout, Token);
        }

        outcome.StoppedIn.ShouldBeNull();
        Subjects().ShouldBe(["Four", "#5 first", "Three", "Two", "One"]);
    }

    [Theory]
    [InlineData("default")]
    [InlineData("scissors")]
    [InlineData("whitespace")]
    public async Task EditAsync_LeavesGitsCommentsOutOfAMessageWhenASquashStops(string cleanup)
    {
        _repository.Git("config", "commit.cleanup", cleanup);
        var five = CommitFile("4.txt", "Five", "five\n");
        var six = CommitFile("4.txt", "Six", "six\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var outcome = await EditAsync([Keep(_four), Squash(six), Keep(five)], head: six);
        outcome.StoppedIn.ShouldBe(OperationInProgress.Rebase);
        foreach (var content in new[] { "six\n", "five\n" })
        {
            _repository.WriteFile("4.txt", content);
            _repository.Git("add", "4.txt");
            outcome = await OperationSteps.ContinueAsync(Writer, context, Timeout, Token);
        }

        outcome.StoppedIn.ShouldBeNull();
        _repository.Git("log", "-1", "--format=%B", "HEAD~1").TrimEnd().ShouldBe("Four");
        Subjects().ShouldBe(["Five", "Four", "Three", "Two", "One"]);
    }

    /// <summary>Stops a history edit at a commit that is to get the changes of others and a new message, in conflict with the commit before.</summary>
    private async Task<(string Conflicting, string Follower)> StopAtACommitWithFollowersAsync(bool squashes)
    {
        var five = CommitFile("4.txt", "Five", "five\n");
        var six = CommitFile("4.txt", "Six", "six\n");
        var seven = CommitFile("7.txt", "Seven");
        (await EditAsync([Drop(five), Keep(six, "#6 new"), squashes ? Squash(seven) : Keep(seven)], head: seven)).StoppedIn.ShouldBe(OperationInProgress.Rebase);
        return (six, seven);
    }

    private async Task<OperationOutcome> LeaveNothingOfItAsync(bool skips)
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        if (skips)
        {
            using var backups = new TestBackups();
            return await OperationSteps.SkipAsync(Writer, backups.Store, context, withoutBackup: false, Timeout, Token);
        }

        _repository.WriteFile("4.txt", "x\n");
        _repository.Git("add", "4.txt");
        return await OperationSteps.ContinueAsync(Writer, context, Timeout, Token);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EditAsync_ACommitOfWhichNothingIsLeftDoesNotGiveItsMessageToTheOneBefore(bool skips)
    {
        await StopAtACommitWithFollowersAsync(squashes: false);

        (await LeaveNothingOfItAsync(skips)).StoppedIn.ShouldBeNull();

        Subjects().ShouldBe(["Seven", "Four", "Three", "Two", "One"]);
        _repository.Git("rev-parse", "HEAD~1").ShouldBe(_four);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EditAsync_ACommitForAnotherOneStaysWhenNothingIsLeftOfThat(bool skips)
    {
        await StopAtACommitWithFollowersAsync(squashes: true);

        (await LeaveNothingOfItAsync(skips)).StoppedIn.ShouldBeNull();

        Subjects().ShouldBe(["#6 new", "Four", "Three", "Two", "One"]);
        _repository.Git("rev-parse", "HEAD~1").ShouldBe(_four);
        _repository.Git("show", "--format=", "--name-only", "HEAD").ShouldBe("7.txt");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EditAsync_ACommitForAnotherOneGoesIntoTheOneThatTheUserMadeOfIt(bool skips)
    {
        await StopAtACommitWithFollowersAsync(squashes: true);
        _repository.WriteFile("4.txt", "resolved\n");
        _repository.Git("commit", "--quiet", "--all", "--message", "Mine");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        using var backups = new TestBackups();

        var outcome = skips
            ? await OperationSteps.SkipAsync(Writer, backups.Store, context, withoutBackup: false, Timeout, Token)
            : await OperationSteps.ContinueAsync(Writer, context, Timeout, Token);

        outcome.StoppedIn.ShouldBeNull();
        Subjects().ShouldBe(["#6 new", "Four", "Three", "Two", "One"]);
        _repository.Git("rev-parse", "HEAD~1").ShouldBe(_four);
        _repository.Git("show", "--format=", "--name-only", "HEAD").Split('\n').ShouldBe(["4.txt", "7.txt"]);
    }

    [Theory]
    [InlineData("pick", true, true)]
    [InlineData("edit", true, true)]
    [InlineData("edit", true, false)]
    [InlineData("edit", false, true)]
    public async Task ACommitForAnotherOneOfARebaseStartedElsewhere_StaysOnlyWhenNothingIsLeftOfThat(string command, bool conflicts, bool skips)
    {
        var five = CommitFile("4.txt", "Five", "five\n");
        var six = CommitFile(conflicts ? "4.txt" : "6.txt", "Six", "six\n");
        var seven = CommitFile("7.txt", "Seven");
        var steps = Path.Combine(_repository.GitDirectory, "steps");
        await File.WriteAllTextAsync(steps, $"drop {five}\n{command} {six}\nfixup {seven}\n", Token);
        _repository.TryGit("-c", $"sequence.editor=cp '{steps.Replace('\\', '/')}'", "rebase", "--interactive", _four);

        (await LeaveNothingOfItAsync(skips)).StoppedIn.ShouldBeNull();

        Subjects().ShouldBe([conflicts ? "Seven" : "Six", "Four", "Three", "Two", "One"]);
        _repository.Git("rev-parse", "HEAD~1").ShouldBe(_four);
        _repository.Git("show", "--format=", "--name-only", "HEAD").Split('\n').ShouldBe(conflicts ? ["7.txt"] : ["6.txt", "7.txt"]);
    }

    [Fact]
    public async Task SkipAsync_KeepsEveryByteOfTheCommandsInTheSteps()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Commands are not bytes on Windows.");
        var five = CommitFile("4.txt", "Five", "five\n");
        var six = CommitFile("4.txt", "Six", "six\n");
        var seven = CommitFile("7.txt", "Seven");
        var steps = Path.Combine(_repository.GitDirectory, "steps");
        await File.WriteAllBytesAsync(steps, Encoding.Latin1.GetBytes($"drop {five}\npick {six}\nfixup {seven}\nexec printf 'caf\u00e9' >.git/out\n"), Token);
        _repository.TryGit("-c", $"sequence.editor=cp '{steps}'", "rebase", "--interactive", _four).ExitCode.ShouldNotBe(0);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        using var backups = new TestBackups();

        (await OperationSteps.SkipAsync(Writers.CreateTrusting(), backups.Store, context, withoutBackup: false, Timeout, Token)).StoppedIn.ShouldBeNull();

        Subjects().ShouldBe(["Seven", "Four", "Three", "Two", "One"]);
        (await File.ReadAllBytesAsync(Path.Combine(_repository.GitDirectory, "out"), Token)).ShouldBe(Encoding.Latin1.GetBytes("caf\u00e9"));
    }

    [Fact]
    public async Task ContinueAsync_ThatGitRefusesLeavesTheStepsForTheCommitAsTheyWere()
    {
        await StopAtACommitWithFollowersAsync(squashes: true);
        _repository.WriteFile("4.txt", "x\n");
        _repository.Git("add", "4.txt");
        _repository.WriteFile("3.txt", "later\n");
        var rest = File.ReadAllText(Path.Combine(_repository.GitDirectory, "rebase-merge", "git-rebase-todo"));
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<OperationStoppedException>(() => OperationSteps.ContinueAsync(Writer, context, Timeout, Token));

        File.ReadAllText(Path.Combine(_repository.GitDirectory, "rebase-merge", "git-rebase-todo")).ShouldBe(rest);
        _repository.Git("add", "3.txt");
        (await OperationSteps.ContinueAsync(Writer, context, Timeout, Token)).StoppedIn.ShouldBeNull();
        Subjects().ShouldBe(["#6 new", "Four", "Three", "Two", "One"]);
        _repository.Git("show", "--format=", "--name-only", "HEAD").Split('\n').ShouldBe(["3.txt", "7.txt"]);
    }

    [Fact]
    public async Task SkipAsync_DoesNotLetAChangedMessageOfARebaseStartedElsewhereGoToTheCommitBefore()
    {
        var five = CommitFile("4.txt", "Five", "five\n");
        var six = CommitFile("4.txt", "Six", "six\n");
        var seven = CommitFile("7.txt", "amend! Six\n\nSix and seven");
        var steps = Path.Combine(_repository.GitDirectory, "steps");
        await File.WriteAllTextAsync(steps, $"drop {five}\np {six}\nexec true\nf -C {seven}\n", Token);
        _repository.TryGit("-c", $"sequence.editor=cp '{steps.Replace('\\', '/')}'", "rebase", "--interactive", _four).ExitCode.ShouldNotBe(0);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        using var backups = new TestBackups();
        var writer = Writers.CreateTrusting();

        var refused = await Should.ThrowAsync<GitRefusedException>(() =>
            OperationSteps.SkipAsync(writer, backups.Store, context, withoutBackup: false, Timeout, Token));

        refused.Output.ShouldContain($"git would change the commit before {six[..7]} with {seven[..7]}");
        Head().ShouldBe(_four);

        await OperationSteps.AbortAsync(writer, backups.Store, context, withoutBackup: false, Token);
        Head().ShouldBe(seven);
    }

    [Fact]
    public async Task EditAsync_KeepsTheMessagesOfTheCommitsAfterASquashThatStopped()
    {
        const string Later = "Seven\n\n#13 explains it\n# Heading\nEnd";
        var five = CommitFile("4.txt", "Five", "five\n");
        var six = CommitFile("4.txt", "Six", "six\n");
        var seven = CommitFile("7.txt", Later);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var outcome = await EditAsync([Keep(_four), Drop(five), Squash(six), Keep(seven)], head: seven);
        outcome.StoppedIn.ShouldBe(OperationInProgress.Rebase);
        _repository.WriteFile("4.txt", "six\n");
        _repository.Git("add", "4.txt");
        outcome = await OperationSteps.ContinueAsync(Writer, context, Timeout, Token);

        outcome.StoppedIn.ShouldBeNull();
        _repository.Git("log", "-1", "--format=%B").TrimEnd().ShouldBe(Later);
        _repository.Git("log", "-1", "--format=%B", "HEAD~1").TrimEnd().ShouldBe("Four");
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(null, true)]
    [InlineData("strip", false)]
    [InlineData("strip", true)]
    [InlineData("scissors", false)]
    [InlineData("scissors", true)]
    [InlineData("verbatim", false)]
    [InlineData("verbatim", true)]
    public async Task EditAsync_KeepsTheWholeMessageWhenASquashStops(string? cleanup, bool skips)
    {
        const string Whole = "#12 Whole\n\n# Heading\n\n# ------------------------ >8 ------------------------\nEnd";
        var whole = CommitFile("4.txt", Whole, "whole\n");
        var five = CommitFile("5.txt", "Five");
        var six = CommitFile("4.txt", "Six", "six\n");
        var seven = CommitFile("4.txt", "Seven", "seven\n");
        _repository.Git("config", "commit.verbose", "true");
        if (cleanup is not null)
        {
            _repository.Git("config", "commit.cleanup", cleanup);
        }

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        using var backups = new TestBackups();

        var outcome = await EditAsync([Keep(whole), Squash(five), Drop(six), Squash(seven)], head: seven);
        outcome.StoppedIn.ShouldBe(OperationInProgress.Rebase);
        _repository.WriteFile("4.txt", "seven\n");
        _repository.Git("add", "4.txt");
        outcome = skips
            ? await OperationSteps.SkipAsync(Writer, backups.Store, context, withoutBackup: false, Timeout, Token)
            : await OperationSteps.ContinueAsync(Writer, context, Timeout, Token);

        outcome.StoppedIn.ShouldBeNull();
        _repository.Git("log", "-1", "--format=%B").TrimEnd().ShouldBe(Whole);
        _repository.Git("rev-parse", "HEAD~1").ShouldBe(_four);
        _repository.Git("show", "HEAD:4.txt").ShouldBe(skips ? "whole" : "seven");
        _repository.Git("ls-files", "5.txt").ShouldBe("5.txt");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SkipAsync_KeepsTheWholeMessageAlsoInARebaseStartedElsewhere(bool afterAnotherSquash)
    {
        const string Whole = "#12 Whole\n\n# Heading\nEnd";
        var whole = CommitFile("4.txt", Whole, "whole\n");
        var five = CommitFile("5.txt", "Five");
        var six = CommitFile("4.txt", "Six", "six\n");
        var seven = CommitFile("4.txt", "Seven", "seven\n");
        var steps = Path.Combine(_repository.GitDirectory, "steps");
        await File.WriteAllTextAsync(steps, $"pick {whole}\n{(afterAnotherSquash ? "fixup" : "drop")} {five}\ndrop {six}\nfixup {seven}\n", Token);
        _repository.TryGit("-c", $"sequence.editor=cp '{steps.Replace('\\', '/')}'", "rebase", "--interactive", _four).ExitCode.ShouldNotBe(0);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        using var backups = new TestBackups();

        (await OperationSteps.SkipAsync(Writer, backups.Store, context, withoutBackup: false, Timeout, Token)).StoppedIn.ShouldBeNull();

        _repository.Git("log", "-1", "--format=%B").TrimEnd().ShouldBe(Whole);
        (Head() == whole).ShouldBe(!afterAnotherSquash);
    }

    [Fact]
    public async Task EditAsync_IgnoresTheUsersEditorsAndRebaseSettings()
    {
        _repository.Git("config", "sequence.editor", "false");
        _repository.Git("config", "core.editor", "false");
        _repository.Git("config", "rebase.autoSquash", "true");
        _repository.Git("config", "rebase.missingCommitsCheck", "error");
        CommitFile("5.txt", "fixup! Three");

        await EditAsync([Drop(_four), Keep(Head(), "Five")], head: Head(), trusted: true);

        Subjects().ShouldBe(["Five", "Three", "Two", "One"]);
    }

    [Fact]
    public async Task EditAsync_AsksOnlyWhenAChangedCommitIsPublished()
    {
        _repository.Git("update-ref", "refs/remotes/origin/main", _two);

        await EditAsync([Keep(_one), Keep(_two), Keep(_four), Keep(_three)]);
        var head = Head();
        var order = _repository.Git("rev-list", "--reverse", "HEAD").Split('\n');
        HistoryEditStep[] steps = [Keep(order[0], "First"), .. order[1..].Select(commit => Keep(commit))];

        (await Should.ThrowAsync<CommitPublishedException>(() => EditAsync(steps, head: head))).RemoteBranch.ShouldBe("origin/main");
        Head().ShouldBe(head);

        await EditAsync(steps, evenIfPublished: true, head: head);
        Subjects().ShouldBe(["Three", "Four", "Two", "First"]);
    }

    [Fact]
    public async Task EditAsync_StartsTheHistoryOnlyWithACommitThatChangesNoFilesOfOthers()
    {
        var five = CommitFile("1.txt", "Five", "five\n");

        var refused = await Should.ThrowAsync<HistoryNotEditableException>(() =>
            EditAsync([Drop(_one), Keep(five), Keep(_two), Keep(_three), Keep(_four)], head: five));

        refused.Message.ShouldContain($"cannot start with {five[..7]}");
        Head().ShouldBe(five);

        (await EditAsync([Keep(_two), Keep(_one), Keep(_three), Keep(_four), Keep(five)], head: five)).StoppedIn.ShouldBeNull();
        Subjects().ShouldBe(["Five", "Four", "Three", "One", "Two"]);
        _repository.Git("log", "-1", "--format=%P", "HEAD~4").Trim().ShouldBeEmpty();
    }

    [Fact]
    public async Task EditAsync_RefusesStepsThatAreNotTheEndOfTheBranch()
    {
        await Should.ThrowAsync<HeadMovedException>(() => EditAsync([Keep(_two), Drop(_three)], head: _three));
        await Should.ThrowAsync<ArgumentException>(() => EditAsync([]));
        await Should.ThrowAsync<ArgumentException>(() => EditAsync([Keep(_two), Drop(_three)]));
        await Should.ThrowAsync<ArgumentException>(() => EditAsync([Keep(_four), Drop(_four)]));
        await Should.ThrowAsync<ArgumentException>(() => EditAsync([Drop(_three), Drop(_four)]));
        await Should.ThrowAsync<ArgumentException>(() => EditAsync([Drop(_three), Squash(_four)]));
        await Should.ThrowAsync<ArgumentException>(() => EditAsync([Keep(_three), new(_four, HistoryEditAction.Squash, "Message")]));
        await Should.ThrowAsync<ArgumentException>(() => EditAsync([Keep(_three), Keep(_four, " \n")]));
        await Should.ThrowAsync<ArgumentException>(() => EditAsync([Keep(_three), Keep("--exec=evil")]));
        await Should.ThrowAsync<ArgumentException>(() => EditAsync([Keep(_three), Keep(_four, "Four\n")]));
        Head().ShouldBe(_four);
    }

    [Fact]
    public async Task EditAsync_ReportsLocalChangesInTheWayAndAMissingIdentity()
    {
        _repository.WriteFile("4.txt", "edited\n");
        await Should.ThrowAsync<GitRefusedException>(() => EditAsync([Keep(_four), Keep(_three)]));
        Head().ShouldBe(_four);

        _repository.Git("checkout", "--quiet", "--", "4.txt");
        _repository.Git("config", "--unset", "user.name");
        _repository.Git("config", "--unset", "user.email");
        _repository.Git("config", "user.useConfigOnly", "true");
        await Should.ThrowAsync<IdentityMissingException>(() => EditAsync([Keep(_three), Keep(_four, "New")]));
        await Should.ThrowAsync<IdentityMissingException>(() => EditAsync([Keep(_four), Keep(_three)]));
        _repository.Git("status", "--porcelain=v2").ShouldBeEmpty();
        Head().ShouldBe(_four);
    }
}
