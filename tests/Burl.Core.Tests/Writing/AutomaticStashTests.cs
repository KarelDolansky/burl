using Burl.Core.Committing;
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

/// <summary>
/// With <c>rebase.autoStash</c> or <c>merge.autoStash</c> git brings the stashed changes back when the stopped operation
/// ends, and overwrites the ignored files that were made meanwhile.
/// </summary>
public sealed class AutomaticStashTests : IDisposable
{
    private const string Mine = "mine\n";
    private const string Stashed = "stashed\n";
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly TestBackups _backups = new();

    /// <summary><c>main</c> stopped tracking <c>settings.txt</c>, and both branches changed <c>a.txt</c>. <c>dev.key</c> was never committed.</summary>
    public AutomaticStashTests()
    {
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        _repository.WriteFile("a.txt", "a\n").WriteFile("settings.txt", "settings\n").Commit("Base");
        _repository.WriteFile(".git/info/exclude", "settings.txt\ndev.key\n");
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.WriteFile("a.txt", "topic\n").Commit("Topic");
        _repository.Git("switch", "--quiet", "main");
        _repository.Git("rm", "--quiet", "settings.txt");
        _repository.WriteFile("a.txt", "main\n").Commit("Main");
        _repository.Git("switch", "--quiet", "topic");
    }

    public static MatrixTheoryData<string, string> Stops { get; } = new(["rebase", "rebase --apply", "merge"], ["settings.txt", "dev.key"]);

    public static MatrixTheoryData<string, string, string> Ends { get; } = new(["rebase", "rebase --apply"], ["continue", "skip"], ["settings.txt", "dev.key"]);

    public void Dispose()
    {
        _backups.Dispose();
        _repository.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RepositoryWriter Writer => Writers.Create();

    private string Read(string path) => File.ReadAllText(_repository.FullPath(path));

    /// <summary>Stops at the conflict in <c>a.txt</c> while the changes of the file are in the automatic stash, and resolves it.</summary>
    private void Stop(string operation, string file)
    {
        _repository.WriteFile(file, Stashed);
        if (file == "dev.key")
        {
            _repository.Git("add", "--force", file);
        }

        var command = operation.Split(' ');
        _repository.TryGit(["-c", $"{command[0]}.autoStash=true", .. command, "main"]).ExitCode.ShouldBe(1);
        File.Exists(_repository.FullPath(file)).ShouldBeFalse();
        _repository.WriteFile("a.txt", "resolved\n");
        _repository.Git("add", "a.txt");
    }

    private Task EndAsync(string step, RepositoryContext context) => step switch
    {
        "continue" => OperationSteps.ContinueAsync(Writer, context, Timeout, Token),
        "skip" => OperationSteps.SkipAsync(Writer, _backups.Store, context, withoutBackup: false, Timeout, Token),
        "commit" => OperationSteps.CommitAsync(Writer, context, "topic", "Merge", Timeout, Token),
        "abort" => OperationSteps.AbortAsync(Writer, _backups.Store, context, withoutBackup: false, Token),
        _ => throw new ArgumentOutOfRangeException(nameof(step), step, null),
    };

    private async Task ShouldBeRefusedAsync(string step, string file, OperationInProgress operation)
    {
        _repository.WriteFile(file, Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var head = _repository.Git("rev-parse", "HEAD");

        (await Should.ThrowAsync<FilesInTheWayException>(() => EndAsync(step, context))).Paths.ShouldBe([file]);

        Read(file).ShouldBe(Mine);
        Read("a.txt").ShouldBe("resolved\n");
        _repository.Git("rev-parse", "HEAD").ShouldBe(head);
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBe(operation);
        _backups.IsEmpty.ShouldBeTrue();

        _repository.DeleteFile(file);
        await EndAsync(step, context);

        Read(file).ShouldBe(Stashed);
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
    }

    [Theory]
    [MemberData(nameof(Ends))]
    public async Task EndOfARebase_IsRefusedWhenTheStashWouldOverwriteAnIgnoredFile(string operation, string step, string file)
    {
        Stop(operation, file);

        await ShouldBeRefusedAsync(step, file, OperationInProgress.Rebase);
    }

    [Theory]
    [InlineData("settings.txt")]
    [InlineData("dev.key")]
    public async Task CommitOfAMerge_IsRefusedWhenTheStashWouldOverwriteAnIgnoredFile(string file)
    {
        Stop("merge", file);

        await ShouldBeRefusedAsync("commit", file, OperationInProgress.Merge);
    }

    [Theory]
    [MemberData(nameof(Stops))]
    public async Task AbortAsync_KeepsACopyOfAnIgnoredFileThatTheStashOverwrites(string operation, string file)
    {
        Stop(operation, file);
        _repository.WriteFile(file, Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        if (InstalledGit.Version < new GitVersion(2, 34, 0) && operation == "merge" && file == "settings.txt")
        {
            await Should.ThrowAsync<GitRefusedException>(() => EndAsync("abort", context));
            Read(file).ShouldBe(Mine);
            Ref().ShouldNotBeNull();
            return;
        }

        if (InstalledGit.Version < new GitVersion(2, 34, 0) && file == "dev.key")
        {
            (await Should.ThrowAsync<ChangesPutAsideException>(() => EndAsync("abort", context))).Place.ShouldBe(StashPlace.List);
            (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
            Read(file).ShouldBe(Mine);
            Stashes().ShouldEndWith(" autostash");
            return;
        }

        await EndAsync("abort", context);

        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
        Read(file).ShouldBe(Stashed);
        var kept = (await DiscardService.ListAsync(Writer, _backups.Store, context, Token)).ShouldHaveSingleItem();
        kept.Paths.ShouldContain(file);
        await DiscardService.UndoAsync(Writer, _backups.Store, context, kept.BackupId, Token);
        Read(file).ShouldBe(Mine);
    }

    [Theory]
    [InlineData("rebase")]
    [InlineData("merge")]
    public async Task AbortAsync_IsRefusedWhenAnIgnoredFolderIsInPlaceOfAFileOfTheStash(string operation)
    {
        Stop(operation, "dev.key");
        _repository.WriteFile("dev.key/mine.txt", Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<FilesInTheWayException>(() => EndAsync("abort", context))).Paths.ShouldBe(["dev.key"]);

        Read("dev.key/mine.txt").ShouldBe(Mine);
        (await StatusService.DetectOperationAsync(context, Token)).ShouldNotBeNull();
        _backups.IsEmpty.ShouldBeTrue();
    }

    private string? Ref() => _repository.TryGit("rev-parse", "--verify", "--quiet", "MERGE_AUTOSTASH") is { ExitCode: 0 } found ? found.StandardOutput.Trim() : null;

    private string Stashes() => _repository.Git("stash", "list", "--format=%H %gs");

    /// <summary>A merge without conflicts of a branch that only adds <c>new.txt</c>, while <c>settings.txt</c> has changes.</summary>
    private void PrepareCleanMerge()
    {
        _repository.Git("switch", "--quiet", "--create", "adds", "main~1");
        _repository.WriteFile("new.txt", "new\n").Commit("Add a file");
        _repository.Git("switch", "--quiet", "topic");
        _repository.Git("config", "merge.autoStash", "true");
        _repository.WriteFile("settings.txt", Stashed);
    }

    private void UseRefs(string format)
    {
        if (format == "reftable" && _repository.HasRefFiles)
        {
            Assert.SkipUnless(InstalledGit.Version >= new GitVersion(2, 46, 0), "Older git cannot change the format.");

            // git before 2.49 does not convert them.
            TestDirectory.Delete(Path.Combine(_repository.GitDirectory, "logs"));
            _repository.Git("refs", "migrate", "--ref-format=reftable");
        }
    }

    private static Task<OperationOutcome> MergeAsync(RepositoryContext context, TimeSpan timeout) =>
        OperationService.MergeAsync(Writers.CreateTrusting(), context, "topic", "refs/heads/adds", timeout, Token);

    [Theory]
    [InlineData("files")]
    [InlineData("reftable")]
    public async Task AbortOfAMergeThatGitRefuses_LeavesTheStashForTheNextOne(string refs)
    {
        UseRefs(refs);

        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("b.txt", "main\n").Commit("Add a file");
        _repository.Git("switch", "--quiet", "topic");
        Stop("merge", "settings.txt");
        var stash = Ref().ShouldNotBeNull();
        _repository.WriteFile("b.txt", Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<GitRefusedException>(() => EndAsync("abort", context))).Output.ShouldContain("'b.txt' not uptodate");

        Read("b.txt").ShouldBe(Mine);
        Ref().ShouldBe(stash);
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBe(OperationInProgress.Merge);
        Stashes().ShouldBeEmpty();

        _repository.Git("checkout", "--", "b.txt");
        await EndAsync("abort", context);

        Read("settings.txt").ShouldBe(Stashed);
        Ref().ShouldBeNull();
        Stashes().ShouldBeEmpty();
    }

    [Fact]
    public async Task MergeAsync_WithoutAnIdentity_DoesNotPutTheChangesAside()
    {
        PrepareCleanMerge();
        Assert.SkipWhen(InstalledGit.Version < new GitVersion(2, 32, 0), "Older git also reads the settings of the user who runs the tests.");
        _repository.Git("config", "--unset", "user.email");
        _repository.Git("config", "user.useConfigOnly", "true");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<IdentityMissingException>(() => MergeAsync(context, Timeout));

        Read("settings.txt").ShouldBe(Stashed);
        Ref().ShouldBeNull();
    }

    [Fact]
    public async Task MergeAsync_ThatIsStoppedBeforeItsCommit_MovesTheChangesToTheListOfStashes()
    {
        PrepareCleanMerge();
        _repository.WriteHook("pre-merge-commit", "#!/bin/sh\nsleep 60\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failure = await Should.ThrowAsync<ChangesPutAsideException>(() => MergeAsync(context, TimeSpan.FromSeconds(3)));

        failure.InnerException.ShouldBeOfType<GitTimeoutException>();
        failure.Message.ShouldBe("git put your changes aside and did not bring them back. They are safe in the newest stash, 'autostash'. Look at what git did, then apply the stash.");
        Read("settings.txt").ShouldBe("settings\n");
        Ref().ShouldBeNull();
        Stashes().ShouldBe($"{failure.Commit} autostash");
        _repository.Git("show", "stash@{0}:settings.txt").ShouldBe(Stashed.TrimEnd());
    }

    [Fact]
    public async Task MergeAsync_ThatAnotherProgramStops_SaysSoAndMovesTheChangesToTheListOfStashes()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no exit code for a stopped program.");
        PrepareCleanMerge();
        _repository.WriteHook("pre-merge-commit", "#!/bin/sh\nkill -KILL $PPID\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failure = await Should.ThrowAsync<ChangesPutAsideException>(() => MergeAsync(context, Timeout));

        failure.Output.ShouldContain("(signal 9)");
        failure.Place.ShouldBe(StashPlace.List);
        Stashes().ShouldBe($"{failure.Commit} autostash");
    }

    [Fact]
    public async Task CommitAsync_ThatIsStoppedAfterIt_MovesTheChangesToTheListOfStashes()
    {
        Stop("merge", "settings.txt");
        _repository.WriteHook("post-commit", "#!/bin/sh\nsleep 60\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failure = await Should.ThrowAsync<ChangesPutAsideException>(() =>
            OperationSteps.CommitAsync(Writers.CreateTrusting(), context, "topic", "Merge", TimeSpan.FromSeconds(3), Token));

        _repository.Git("log", "-1", "--format=%s").ShouldBe("Merge");
        Ref().ShouldBeNull();
        Stashes().ShouldBe($"{failure.Commit} autostash");
    }

    /// <summary>git ends with success then, and only its message says where the changes are.</summary>
    [Theory]
    [InlineData("merge", "post-merge")]
    [InlineData("commit", "post-commit")]
    [InlineData("rebase", "post-rewrite")]
    public async Task AnOperationThatIsDone_SaysThatTheChangesDidNotComeBack(string operation, string hook)
    {
        PrepareCleanMerge();
        _repository.Git("config", "rebase.autoStash", "true");
        if (operation == "commit")
        {
            _repository.Git("merge", "--quiet", "--no-commit", "adds");
        }

        _repository.WriteHook(hook, "#!/bin/sh\necho hook > settings.txt\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var writer = Writers.CreateTrusting();

        var failure = await Should.ThrowAsync<ChangesPutAsideException>(() => operation switch
        {
            "merge" => OperationService.MergeAsync(writer, context, "topic", "refs/heads/adds", Timeout, Token),
            "commit" => OperationSteps.CommitAsync(writer, context, "topic", "Merge", Timeout, Token),
            _ => OperationService.RebaseAsync(writer, context, "topic", "refs/heads/adds", Timeout, Token),
        });

        failure.InnerException.ShouldBeNull();
        failure.Place.ShouldBe(StashPlace.List);
        Stashes().ShouldBe($"{failure.Commit} autostash");
        _repository.Git("show", "stash@{0}:settings.txt").ShouldBe(Stashed.TrimEnd());
        Read("settings.txt").ShouldBe("hook\n");
        File.Exists(_repository.FullPath("new.txt")).ShouldBeTrue();
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
    }

    [Fact]
    public async Task ChangesThatComeBackWithConflicts_AreNotReportedAsPutAside()
    {
        _repository.Git("config", "rebase.autoStash", "true");
        _repository.Git("switch", "--quiet", "--create", "adds", "main~1");
        _repository.WriteFile("settings.txt", "adds\n").Commit("Change the settings");
        _repository.Git("switch", "--quiet", "topic");
        _repository.WriteFile("settings.txt", Stashed);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await OperationService.RebaseAsync(Writer, context, "topic", "refs/heads/adds", Timeout, Token)).StoppedIn.ShouldBeNull();

        Read("settings.txt").ShouldContain("<<<<<<<");
        _repository.Git("ls-files", "--unmerged").ShouldNotBeEmpty();
        _repository.Git("stash", "list").ShouldNotBeEmpty();
    }

    [Theory]
    [InlineData("merge")]
    [InlineData("merge --squash")]
    public async Task CommitAsync_ThatAHookRefuses_LeavesTheChangesForTheNextOne(string merge)
    {
        Stop(merge, "settings.txt");
        Assert.SkipWhen(merge != "merge" && Ref() is null, "Older git put the changes of a squashed merge in the list of stashes.");
        var stash = Ref().ShouldNotBeNull();
        _repository.WriteHook("pre-commit", "#!/bin/sh\nexit 1\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        Task<CommitResult> CommitAsync() => OperationSteps.CommitAsync(Writers.CreateTrusting(), context, "topic", "Merge", Timeout, Token);
        await Should.ThrowAsync<CommitRefusedException>(CommitAsync);

        Ref().ShouldBe(stash);
        Stashes().ShouldBeEmpty();

        _repository.WriteHook("pre-commit", "#!/bin/sh\nexit 0\n");
        await CommitAsync();

        Read("settings.txt").ShouldBe(Stashed);
        Ref().ShouldBeNull();
    }

    [Fact]
    public async Task MergeAsync_KeepsTheChangesThatAnEarlierOneLeftBehind()
    {
        PrepareCleanMerge();
        _repository.WriteFile("a.txt", Mine);
        var earlier = _repository.Git("stash", "create");
        _repository.Git("update-ref", "MERGE_AUTOSTASH", earlier);
        _repository.Git("checkout", "--", "a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await MergeAsync(context, Timeout);

        Read("new.txt").ShouldBe("new\n");
        Read("settings.txt").ShouldBe(Stashed);
        Ref().ShouldBeNull();
        Stashes().ShouldBe($"{earlier} autostash");
    }

    /// <summary>What a merge leaves that was stopped before it was in progress: changes of <c>settings.txt</c> only in the ref.</summary>
    private string LeaveBehind()
    {
        _repository.WriteFile("settings.txt", Stashed);
        var stash = _repository.Git("stash", "create");
        _repository.Git("update-ref", "MERGE_AUTOSTASH", stash);
        _repository.Git("checkout", "--", "settings.txt");
        return stash;
    }

    [Theory]
    [InlineData("files")]
    [InlineData("reftable")]
    public async Task KeepAsync_AddsTheChangesThatAMergeLeftBehindToTheListOfStashes(string refs)
    {
        UseRefs(refs);

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        (await StatusService.GetStatusAsync(context, Token)).LeftStash.ShouldBeNull();
        var stash = LeaveBehind();
        (await StatusService.GetStatusAsync(context, Token)).LeftStash.ShouldBe(stash);

        await StashWriteService.KeepAsync(Writer, context, stash, Token);

        Ref().ShouldBeNull();
        Stashes().ShouldBe($"{stash} autostash");
        Read("settings.txt").ShouldBe("settings\n");
        (await StatusService.GetStatusAsync(context, Token)).LeftStash.ShouldBeNull();
        await Should.ThrowAsync<StashNotFoundException>(() => StashWriteService.KeepAsync(Writer, context, stash, Token));
        Stashes().ShouldBe($"{stash} autostash");
    }

    [Fact]
    public async Task KeepAsync_LeavesOtherChangesAlone()
    {
        var seen = LeaveBehind();
        _repository.WriteFile("a.txt", Mine);
        var newer = _repository.Git("stash", "create");
        _repository.Git("update-ref", "MERGE_AUTOSTASH", newer);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<StashNotFoundException>(() => StashWriteService.KeepAsync(Writer, context, seen, Token));

        Ref().ShouldBe(newer);
        Stashes().ShouldBeEmpty();
    }

    [Fact]
    public async Task KeepAsync_LeavesTheChangesToAMergeInProgress()
    {
        Stop("merge", "settings.txt");
        var stash = Ref().ShouldNotBeNull();
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await StatusService.GetStatusAsync(context, Token)).LeftStash.ShouldBeNull();
        await Should.ThrowAsync<StashNotFoundException>(() => StashWriteService.KeepAsync(Writer, context, stash, Token));

        Ref().ShouldBe(stash);
        Stashes().ShouldBeEmpty();
    }

    [Theory]
    [InlineData("files")]
    [InlineData("reftable")]
    public async Task CommitAsync_SaysThatGitDeletedTheChangesThatAMergeLeftBehind(string refs)
    {
        UseRefs(refs);
        var deleted = LeaveBehind();
        _repository.DamageObject(deleted, ObjectDamage.Deleted);
        _repository.WriteFile("a.txt", Mine).Git("add", "a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        (await StatusService.GetStatusAsync(context, Token)).LeftStash.ShouldBeNull();

        var failure = await Should.ThrowAsync<ChangesPutAsideException>(() => EndAsync("commit", context));

        failure.Commit.ShouldBe(deleted);
        failure.Place.ShouldBe(StashPlace.Deleted);
        failure.Message.ShouldContain("not in the repository any more");
        _repository.Git("log", "-1", "--format=%s").ShouldBe("Merge");
        Stashes().ShouldBeEmpty();
    }

    /// <summary>The automatic stash of the operation in progress.</summary>
    private string StashOf(string operation) => operation == "merge" ? Ref().ShouldNotBeNull() : Read(".git/rebase-merge/autostash").Trim();

    [Theory]
    [InlineData("merge", "commit", "files")]
    [InlineData("merge", "commit", "reftable")]
    [InlineData("merge", "abort", "files")]
    [InlineData("merge", "abort", "reftable")]
    [InlineData("rebase", "continue", "files")]
    public async Task AnOperationIsNotEndedWhileGitCannotReadItsStash(string operation, string step, string refs)
    {
        UseRefs(refs);
        Stop(operation, "settings.txt");
        var stash = StashOf(operation);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        using (HeldFile.HideContent(_repository.FullPath($".git/objects/{stash[..2]}/{stash[2..]}")))
        {
            (await Should.ThrowAsync<GitRefusedException>(() => EndAsync(step, context))).Output.ShouldContain(stash);
            (await StatusService.DetectOperationAsync(context, Token)).ShouldNotBeNull();
        }

        await EndAsync(step, context);

        Read("settings.txt").ShouldBe(Stashed);
    }

    [Theory]
    [InlineData("files")]
    [InlineData("reftable")]
    public async Task MergeAsync_DoesNotStartWhileGitCannotReadTheChangesThatAnEarlierOneLeftBehind(string refs)
    {
        UseRefs(refs);
        PrepareCleanMerge();
        var stash = LeaveBehind();
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        using (HeldFile.HideContent(_repository.FullPath($".git/objects/{stash[..2]}/{stash[2..]}")))
        {
            await Should.ThrowAsync<GitRefusedException>(() => MergeAsync(context, Timeout));
            (await StatusService.GetStatusAsync(context, Token)).LeftStash.ShouldBeNull();
        }

        Ref().ShouldBe(stash);
        (await StatusService.GetStatusAsync(context, Token)).LeftStash.ShouldBe(stash);
    }

    [Theory]
    [InlineData("merge", "commit", "files")]
    [InlineData("merge", "commit", "reftable")]
    [InlineData("merge", "abort", "files")]
    [InlineData("merge", "abort", "reftable")]
    [InlineData("rebase", "continue", "files")]
    [InlineData("rebase", "skip", "files")]
    [InlineData("rebase", "abort", "files")]
    public async Task AnOperationEndsAlsoWhenGitDeletedItsStash(string operation, string step, string refs)
    {
        UseRefs(refs);
        Stop(operation, "settings.txt");
        var deleted = StashOf(operation);
        _repository.DamageObject(deleted, ObjectDamage.Deleted);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failure = await Should.ThrowAsync<ChangesPutAsideException>(() => EndAsync(step, context));

        failure.Commit.ShouldBe(deleted);
        failure.Place.ShouldBe(StashPlace.Deleted);
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
        Stashes().ShouldBeEmpty();
    }

    [Theory]
    [InlineData("rebase")]
    [InlineData("cherry-pick")]
    [InlineData("revert")]
    public async Task ContinueAsync_DoesNotMixTheChangesThatAMergeLeftBehindWithTheCommits(string operation)
    {
        _repository.WriteFile("a.txt", "topic 2\n").Commit("Topic 2");
        if (operation == "revert")
        {
            _repository.WriteFile("a.txt", "topic 3\n").Commit("Topic 3");
        }
        else if (operation == "cherry-pick")
        {
            _repository.Git("switch", "--quiet", "--create", "picks", "main~1");
            _repository.WriteFile("a.txt", "picks\n").Commit("Picks");
        }

        string[] arguments = operation switch
        {
            "rebase" => ["rebase", "main"],
            "cherry-pick" => ["cherry-pick", "topic~1", "topic"],
            _ => ["revert", "--no-edit", "HEAD~1", "HEAD~2"],
        };
        _repository.TryGit(arguments).ExitCode.ShouldNotBe(0);
        _repository.WriteFile("a.txt", "resolved\n").Git("add", "a.txt");
        if (operation != "rebase")
        {
            _repository.Git("commit", "--quiet", "--no-edit");
        }

        _repository.WriteFile("other.txt", "other\n").Git("add", "other.txt");
        var stash = _repository.Git("stash", "create");
        _repository.Git("rm", "--quiet", "--force", "other.txt");
        _repository.Git("update-ref", "MERGE_AUTOSTASH", stash);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await OperationSteps.ContinueAsync(Writer, context, Timeout, Token);

        File.Exists(_repository.FullPath("other.txt")).ShouldBeFalse();
        Ref().ShouldBeNull();
        Stashes().ShouldBe($"{stash} autostash");
    }

    [Fact]
    public async Task RebaseAsync_ThatAHookRefuses_DoesNotHideTheChanges()
    {
        PrepareCleanMerge();
        _repository.Git("config", "rebase.autoStash", "true");
        _repository.WriteHook("pre-rebase", "#!/bin/sh\necho 'not today' >&2\nexit 1\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        Task<OperationOutcome> RebaseAsync() => OperationService.RebaseAsync(Writers.CreateTrusting(), context, "topic", "refs/heads/adds", Timeout, Token);
        if (InstalledGit.Version < new GitVersion(2, 47, 0))
        {
            var failure = await Should.ThrowAsync<ChangesPutAsideException>(RebaseAsync);
            failure.Output.ShouldContain("not today");
            Stashes().ShouldBe($"{failure.Commit} autostash");
        }
        else
        {
            (await Should.ThrowAsync<GitRefusedException>(RebaseAsync)).Output.ShouldContain("not today");
            Read("settings.txt").ShouldBe(Stashed);
        }

        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
    }

    [Fact]
    public async Task RebaseAsync_ThatIsStoppedBeforeItsStart_MovesTheChangesToTheListOfStashes()
    {
        PrepareCleanMerge();
        _repository.Git("config", "rebase.autoStash", "true");
        _repository.WriteHook("pre-rebase", "#!/bin/sh\nsleep 60\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failure = await Should.ThrowAsync<ChangesPutAsideException>(() =>
            OperationService.RebaseAsync(Writers.CreateTrusting(), context, "topic", "refs/heads/adds", TimeSpan.FromSeconds(3), Token));

        failure.InnerException.ShouldBeOfType<GitTimeoutException>();
        Stashes().ShouldBe($"{failure.Commit} autostash");
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
    }

    [Fact]
    public async Task AbortAsync_EndsARebaseThatNeverStarted()
    {
        _repository.WriteFile("settings.txt", Stashed);
        var stash = _repository.Git("stash", "create");
        _repository.Git("checkout", "--", "settings.txt");
        _repository.WriteFile(".git/rebase-merge/autostash", stash + "\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<ChangesPutAsideException>(() => EndAsync("abort", context))).Commit.ShouldBe(stash);

        Stashes().ShouldBe($"{stash} autostash");
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
    }

    public static MatrixTheoryData<string, string> StagedVersions { get; } =
        new(["merge commit", "merge abort", "rebase continue", "rebase skip", "rebase abort", "rebase --apply abort"], ["changed", "deleted"]);

    [Theory]
    [MemberData(nameof(StagedVersions))]
    public async Task AStashIsKeptWhenGitDoesNotBringBackAVersionThatWasOnlyStaged(string operationAndStep, string since)
    {
        _repository.WriteFile("notes.txt", "notes\n").Commit("Add notes");
        _repository.WriteFile("notes.txt", Mine).Git("add", "notes.txt");
        if (since == "changed")
        {
            _repository.WriteFile("notes.txt", "later\n");
        }
        else
        {
            _repository.DeleteFile("notes.txt");
        }

        var step = operationAndStep[(operationAndStep.LastIndexOf(' ') + 1)..];
        var operation = operationAndStep[..^(step.Length + 1)];
        Stop(operation, "dev.key");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failure = await Should.ThrowAsync<ChangesPutAsideException>(() => EndAsync(step, context));

        failure.Message.ShouldContain("'notes.txt'");
        failure.Place.ShouldBe(StashPlace.List);
        Stashes().ShouldBe($"{failure.Commit} autostash");
        _repository.Git("show", $"{failure.Commit}^2:notes.txt").ShouldBe(Mine.TrimEnd());
        Read("dev.key").ShouldBe(Stashed);
        File.Exists(_repository.FullPath("notes.txt")).ShouldBe(since == "changed");
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
    }

    [Theory]
    [InlineData("merge", "abort")]
    [InlineData("rebase", "abort")]
    public async Task NoStashIsLeftWhenWhatWasStagedIsBack(string operation, string step)
    {
        _repository.WriteFile("notes.txt", Mine).Git("add", "notes.txt");
        Stop(operation, "dev.key");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await EndAsync(step, context);

        Read("notes.txt").ShouldBe(Mine);
        Read("dev.key").ShouldBe(Stashed);
        Stashes().ShouldBeEmpty();
    }

    /// <summary>A hook that refuses changes of the list of stashes, as a full disk or a held lock does.</summary>
    /// <param name="always">Otherwise only the first time.</param>
    private void RefuseStashes(bool always) => _repository.WriteHook("reference-transaction", $"""
        #!/bin/sh
        [ "$1" = prepared ] || exit 0
        while read -r old new ref; do
          [ "$ref" = refs/stash ] || continue
          {(always ? string.Empty : "[ -e \".git/refused\" ] && continue")}
          : > ".git/refused"
          exit 1
        done
        exit 0
        """ + "\n");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RebaseAsync_SaysWhereTheChangesAreThatGitCouldNeitherBringBackNorStash(bool always)
    {
        PrepareCleanMerge();
        _repository.Git("restore", "settings.txt");
        _repository.Git("switch", "--quiet", "adds");
        _repository.Git("config", "rebase.autoStash", "true");
        _repository.WriteFile("a.txt", Mine);
        RefuseStashes(always);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failure = await Should.ThrowAsync<ChangesPutAsideException>(() =>
            OperationService.RebaseAsync(Writers.CreateTrusting(), context, "adds", "refs/heads/topic", Timeout, Token));

        failure.InnerException.ShouldBeNull();
        _repository.Git("show", $"{failure.Commit}:a.txt").ShouldBe(Mine.TrimEnd());
        Stashes().ShouldBe(always ? string.Empty : $"{failure.Commit} autostash");
        failure.Message.ShouldContain(always ? $"git stash store {failure.Commit}" : "newest stash");
        (await StatusService.DetectOperationAsync(context, Token)).ShouldBeNull();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AbortAsync_SaysWhereTheChangesOfARebaseAreThatNeverStarted(bool always)
    {
        _repository.WriteFile("settings.txt", Stashed);
        var stash = _repository.Git("stash", "create");
        _repository.Git("checkout", "--", "settings.txt");
        _repository.WriteFile(".git/rebase-merge/autostash", stash + "\n");
        RefuseStashes(always);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failure = await Should.ThrowAsync<ChangesPutAsideException>(() =>
            OperationSteps.AbortAsync(Writers.CreateTrusting(), _backups.Store, context, withoutBackup: false, Token));

        failure.Commit.ShouldBe(stash);
        failure.Message.ShouldContain(always ? $"git stash store {stash}" : "newest stash");
        Stashes().ShouldBe(always ? string.Empty : $"{stash} autostash");
    }
}
