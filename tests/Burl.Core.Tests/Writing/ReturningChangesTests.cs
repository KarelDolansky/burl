using System.Text;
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
/// git puts a changed image aside for a merge or rebase and brings it back, while <c>.gitattributes</c> calls all files text.
/// The branch <c>topic</c> is merged into <c>main</c>, or <c>main</c> is rebased onto it.
/// </summary>
public sealed class ReturningChangesTests : IDisposable
{
    private const string Image = "assets/logo.png";
    private const string AllText = "* text\n";
    private const string ExceptImages = "* text\n*.png -text\n";
    private const string CallAllText = "mkdir -p .git/info\necho '* text' > .git/info/attributes\n";
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);
    private static readonly byte[] Old = [0, .. Encoding.ASCII.GetBytes("abcdefghijklmnopqrstuvwxyz0123456789"), 0];
    private static readonly byte[] Changed = [.. Old, 0x0A, 1, 0x0A, 2];
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly TestBackups _backups = new();
    private readonly SessionTempDirectory _temp = new();

    public ReturningChangesTests()
    {
        foreach (var setting in new[] { "user.name=Alice Example", "user.email=alice@example.com", "core.autocrlf=true", "core.safecrlf=false", "merge.autoStash=true", "rebase.autoStash=true" })
        {
            _repository.Git(["config", .. setting.Split('=')]);
        }
    }

    public void Dispose()
    {
        _temp.Dispose();
        _backups.Dispose();
        _repository.Dispose();
    }

    public static TheoryData<string, string> Steps { get; } = new()
    {
        { "rebase", "abort" },
        { "rebase", "continue" },
        { "rebase", "skip" },
        { "rebase --apply", "abort" },
        { "rebase --apply", "continue" },
        { "merge", "abort" },
        { "merge", "commit" },
    };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static bool ReadsAttributesOfCommits => new GitCapabilities(InstalledGit.Version).ReadsAttributesOfCommits;

    /// <summary>The settings changed after the changes had been put aside.</summary>
    [Theory]
    [MemberData(nameof(Steps))]
    public async Task AStepThatWouldDamageTheChanges_IsRefused(string operation, string step)
    {
        LeaveLineFeedsAlone();
        Stop(operation, AllText);
        _repository.Git("config", "core.autocrlf", "true");
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var head = _repository.Git("rev-parse", "HEAD");

        var failure = await Should.ThrowAsync<BinaryAsTextException>(() => EndAsync(step, repository));

        failure.Damage.ShouldBe(BinaryDamage.Prevented);
        failure.Paths.ShouldBe([Image]);
        failure.Message.ShouldContain("Add a line such as '*.png -text' at the end of .git/info/attributes, then try again.");
        (await StatusService.DetectOperationAsync(repository, Token)).ShouldNotBeNull();
        _repository.Git("rev-parse", "HEAD").ShouldBe(head);
        Read(Image).ShouldBe(Old);
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("resolved\n");

        _repository.WriteFile(".git/info/attributes", "*.png -text\n");
        await EndAsync(step, repository);

        await ShouldBeBackAsync(repository);
    }

    /// <summary>git does not track the attributes, so the commit that the abort goes back to does not have them.</summary>
    [Theory]
    [InlineData("merge")]
    [InlineData("rebase")]
    public async Task AnAbortWithUntrackedAttributesThatWouldDamageTheChanges_IsRefused(string operation)
    {
        LeaveLineFeedsAlone();
        Stop(operation, attributes: null);
        _repository.WriteFile(".gitattributes", AllText);
        _repository.Git("config", "core.autocrlf", "true");
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failure = await Should.ThrowAsync<BinaryAsTextException>(() => EndAsync("abort", repository));

        failure.Damage.ShouldBe(BinaryDamage.Prevented);
        Read(Image).ShouldBe(Old);
    }

    [Theory]
    [MemberData(nameof(Steps))]
    public async Task AStepWithTheSettingsFromBefore_BringsTheChangesBack(string operation, string step)
    {
        LeaveLineFeedsAlone();
        Stop(operation, AllText);
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await EndAsync(step, repository);

        await ShouldBeBackAsync(repository);
    }

    /// <summary>The attributes that protect the image are in a commit of the user, or among the changes that are put aside.</summary>
    [Theory]
    [MemberData(nameof(Steps))]
    public async Task AStepWithAnExceptionOfTheUser_BringsTheChangesBack(string operation, string step)
    {
        foreach (var place in new[] { "commit before the conflict", "commit after the conflict", "folder" })
        {
            using var test = new ReturningChangesTests();
            switch (place)
            {
                case "commit before the conflict":
                    test.Stop(operation, AllText, mine: ExceptImages);
                    break;
                case "commit after the conflict":
                    test.Stop(operation, AllText, last: ExceptImages);
                    break;
                default:
                    test.Stop(operation, AllText, uncommitted: ExceptImages);
                    break;
            }

            await using var repository = await Infrastructure.Repositories.OpenAsync(test._repository.Path);

            await test.EndAsync(step, repository);

            await test.ShouldBeBackAsync(repository);
        }
    }

    /// <summary>The commits that are applied bring the exception. An abort takes it away again.</summary>
    [Theory]
    [MemberData(nameof(Steps))]
    public async Task AStepWithAnExceptionOfTheOtherSide_IsRefusedOnlyWhenItGoesAway(string operation, string step)
    {
        LeaveLineFeedsAlone();
        Stop(operation, AllText, theirs: ExceptImages);
        _repository.Git("config", "core.autocrlf", "true");
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        if (step == "abort")
        {
            var failure = await Should.ThrowAsync<BinaryAsTextException>(() => EndAsync(step, repository));
            failure.Damage.ShouldBe(ReadsAttributesOfCommits ? BinaryDamage.Prevented : BinaryDamage.BroughtBack);
            failure.Paths.ShouldBe([Image]);
            return;
        }

        await EndAsync(step, repository);

        await ShouldBeBackAsync(repository);
    }

    /// <summary>Contents that are not read into memory are looked at too.</summary>
    [Fact]
    public async Task ABigFileThatWouldComeBackDamaged_IsNamed()
    {
        byte[] big = [0, .. Enumerable.Repeat((byte)'a', 3_000_000), 0x0A, 1];
        LeaveLineFeedsAlone();
        Stop("rebase", AllText, image: big);
        _repository.Git("config", "core.autocrlf", "true");
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failure = await Should.ThrowAsync<BinaryAsTextException>(() => EndAsync("abort", repository));

        failure.Damage.ShouldBe(BinaryDamage.Prevented);
        failure.Paths.ShouldBe([Image]);

        LeaveLineFeedsAlone();
        await EndAsync("abort", repository);

        Read(Image).ShouldBe(big);
    }

    /// <summary>The attributes come with the commits. An older git cannot read them, so the damage is found afterwards.</summary>
    [Theory]
    [InlineData("merge")]
    [InlineData("rebase")]
    public async Task CommitsWithAttributesThatWouldDamageTheChanges_AreNotTaken(string operation)
    {
        CreateBranches(attributes: null, theirs: AllText);
        _repository.WriteFile(Image, Changed);
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failure = await Should.ThrowAsync<BinaryAsTextException>(() => StartAsync(operation, repository));

        failure.Paths.ShouldBe([Image]);
        if (!ReadsAttributesOfCommits)
        {
            failure.Damage.ShouldBe(BinaryDamage.BroughtBack);
            ShouldBeInAStash(Changed);
            return;
        }

        failure.Damage.ShouldBe(BinaryDamage.Prevented);
        Read(Image).ShouldBe(Changed);
        _repository.Git("log", "-1", "--format=%s").ShouldBe("Mine");
        _repository.Git("stash", "list").ShouldBeEmpty();
    }

    /// <summary>Only the other side calls all files text, but it is not the only one that counts.</summary>
    [Theory]
    [InlineData("merge", true)]
    [InlineData("rebase", true)]
    [InlineData("merge", false)]
    [InlineData("rebase", false)]
    public async Task ChangesWithAnExceptionOfTheUser_ComeBack(string operation, bool isCommitted)
    {
        CreateBranches(AllText, mine: isCommitted ? ExceptImages : null);
        if (!isCommitted)
        {
            _repository.WriteFile(".gitattributes", ExceptImages);
        }

        _repository.WriteFile(Image, Changed);
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StartAsync(operation, repository);

        await ShouldBeBackAsync(repository);
        _repository.TryGit("merge-base", "--is-ancestor", "topic", "HEAD").ExitCode.ShouldBe(0);
    }

    /// <summary>
    /// The other side calls all files text, and new attributes of the user protect the image. Untracked ones stay while the
    /// changes are put aside, and staged ones come back with the image.
    /// </summary>
    [Theory]
    [InlineData("merge", false)]
    [InlineData("rebase", false)]
    [InlineData("merge", true)]
    [InlineData("rebase", true)]
    public async Task ChangesWithANewExceptionOfTheUser_ComeBack(string operation, bool isStaged)
    {
        CreateBranches(attributes: null, theirs: AllText);
        _repository.WriteFile("assets/.gitattributes", "*.png -text\n").WriteFile(Image, Changed);
        if (isStaged)
        {
            _repository.Git("add", "assets/.gitattributes");
        }

        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StartAsync(operation, repository);

        await ShouldBeBackAsync(repository);
    }

    /// <summary>The upstream is where the commit of the user begins, so its attributes do not come back.</summary>
    [Theory]
    [InlineData("merge")]
    [InlineData("rebase")]
    [InlineData("pull")]
    public async Task AnUpstreamWithNothingNew_DoesNotCount(string operation)
    {
        using var source = TestRepository.Create();
        source.WriteFile(".gitattributes", AllText).WriteFile(Image, Old).Commit("First");
        Follow(source);
        _repository.WriteFile(".gitattributes", ExceptImages).Commit("Images are no text");
        _repository.WriteFile(Image, Changed);
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        if (operation == "pull")
        {
            await PullAsync(repository, PullMode.Rebase);
        }
        else
        {
            await StartAsync(operation, repository, "refs/remotes/origin/main");
        }

        await ShouldBeBackAsync(repository);
    }

    [Fact]
    public async Task TheMessageOfTheCommitWithTheException_CanBeChanged()
    {
        Assert.SkipWhen(InstalledGit.Version < new GitVersion(2, 32, 0), "Changing messages needs git 2.32 or newer.");
        _repository.WriteFile(".gitattributes", AllText).WriteFile(Image, Old).Commit("First");
        var head = _repository.WriteFile(".gitattributes", ExceptImages).Commit("Images are no text");
        _repository.WriteFile(Image, Changed);
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await HistoryEditService.EditAsync(
            Writers.CreateTrusting(), _temp, repository, new HistoryEdit("main", head, [new(head, HistoryEditAction.Keep, "Images are binary")], EvenIfPublished: true), Timeout, Token);

        _repository.Git("log", "-1", "--format=%s").ShouldBe("Images are binary");
        await ShouldBeBackAsync(repository);
    }

    /// <summary>git brings a file back under the name that the other side gave it, and by the attributes of that name.</summary>
    [Theory]
    [InlineData("merge")]
    [InlineData("rebase")]
    [InlineData("pull")]
    [InlineData("continue")]
    [InlineData("commit")]
    public async Task ARenameThatTakesTheExceptionAway_IsNotDone(string operation)
    {
        const string Exception = "* text\nassets/*.png -text\n";
        using var source = TestRepository.Create();
        if (operation == "pull")
        {
            source.WriteFile(".gitattributes", Exception).WriteFile(Image, Old).Commit("First");
            Follow(source);
            source.Git("mv", "assets", "static");
            source.Commit("Move");
        }
        else
        {
            CreateBranches(Exception, moves: true, conflicts: operation is "continue" or "commit");
        }

        _repository.WriteFile(Image, Changed);
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        if (operation is "continue" or "commit")
        {
            _repository.TryGit(operation == "commit" ? "merge" : "rebase", "topic").ExitCode.ShouldBe(1);
            Resolve();
        }

        var failure = await Should.ThrowAsync<BinaryAsTextException>(() => operation switch
        {
            "pull" => PullAsync(repository, PullMode.Default),
            "continue" or "commit" => EndAsync(operation, repository),
            _ => StartAsync(operation, repository),
        });

        failure.Damage.ShouldBe(BinaryDamage.Prevented);
        failure.Paths.ShouldBe([Image]);
        File.Exists(_repository.FullPath("static/logo.png")).ShouldBe(operation is "continue" or "commit");
        _repository.Git("stash", "list").ShouldBeEmpty();
    }

    /// <summary>Until the later commit is applied the file has its old name, which the attributes do not protect.</summary>
    [Theory]
    [InlineData("continue")]
    [InlineData("skip")]
    [InlineData("abort")]
    public async Task ARenameInALaterCommitOfTheUser_DoesNotCountBefore(string step)
    {
        CreateBranches("* text\nstatic/*.png -text\n", conflicts: true);
        _repository.Git("mv", "assets", "static");
        _repository.Commit("Move");
        _repository.WriteFile("static/logo.png", Changed);
        _repository.TryGit("rebase", "topic").ExitCode.ShouldBe(1);
        File.Exists(_repository.FullPath(Image)).ShouldBeTrue();
        Resolve();
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await EndAsync(step, repository);

        Read("static/logo.png").ShouldBe(Changed);
        _repository.Git("stash", "list").ShouldBeEmpty();
    }

    [Fact]
    public async Task AMergeStrategyThatTakesNothing_IsNotRefused()
    {
        CreateBranches(ExceptImages, theirs: AllText);
        _repository.Git("config", "branch.main.mergeOptions", "-s ours");
        _repository.WriteFile(Image, Changed);
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StartAsync("merge", repository);

        await ShouldBeBackAsync(repository);
        _repository.TryGit("merge-base", "--is-ancestor", "topic", "HEAD").ExitCode.ShouldBe(0);
    }

    /// <summary>The other side renames the file and changes the attributes too, which an older git cannot tell before.</summary>
    [Theory]
    [InlineData("merge")]
    [InlineData("rebase")]
    public async Task ARenamedFileThatCameBackDamaged_IsFound(string operation)
    {
        CreateBranches("*.png -text\n", mine: "# mine\n*.png -text\n", theirs: "*.png -text\nstatic/* text\n", moves: true);
        _repository.WriteFile(Image, Changed);
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failure = await Should.ThrowAsync<BinaryAsTextException>(() => StartAsync(operation, repository));

        failure.Damage.ShouldBe(BinaryDamage.BroughtBack);
        failure.Paths.ShouldBe(["static/logo.png"]);
        Read("static/logo.png").ShouldNotBe(Changed);
        ShouldBeInAStash(Changed);
    }

    [Fact]
    public async Task ARenamedFileThatAStashDamages_IsFound()
    {
        CreateBranches("* text\nassets/*.png -text\n", moves: true);
        _repository.WriteFile(Image, Changed);
        _repository.Git("stash", "push", "--quiet");
        _repository.Git("merge", "--quiet", "topic");

        var failure = await Should.ThrowAsync<BinaryAsTextException>(PopAsync);

        failure.Damage.ShouldBe(BinaryDamage.StashApplied);
        failure.Paths.ShouldBe(["static/logo.png"]);
        ShouldBeInAStash(Changed);
    }

    [Theory]
    [InlineData("merge")]
    [InlineData("rebase")]
    [InlineData("pop")]
    public async Task ARenamedFile_ComesBackAsItWas(string operation)
    {
        CreateBranches(ExceptImages, moves: true);
        _repository.WriteFile(Image, Changed);
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        if (operation == "pop")
        {
            _repository.Git("stash", "push", "--quiet");
            _repository.Git("merge", "--quiet", "topic");
            await PopAsync();
        }
        else
        {
            await StartAsync(operation, repository);
        }

        Read("static/logo.png").ShouldBe(Changed);
        _repository.Git("stash", "list").ShouldBeEmpty();
    }

    /// <summary>A setting lets git move a new file into the renamed folder. Burl does not look for it there.</summary>
    [Fact]
    public async Task AFileThatIsNotWhereItWas_StaysInAStash()
    {
        _repository.Git("config", "merge.directoryRenames", "true");
        CreateBranches(ExceptImages, moves: true);
        _repository.WriteFile("assets/new.png", Changed);
        _repository.Git("add", "assets/new.png");
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failure = await Should.ThrowAsync<ChangesPutAsideException>(() => StartAsync("merge", repository));

        failure.Place.ShouldBe(StashPlace.List);
        failure.Message.ShouldContain("git brought back the changes that it had put aside, but Burl could not compare them with what they were: 'assets/new.png' is not in the folder.");
        Read("static/new.png").ShouldBe(Changed);
        _repository.Git("stash", "list").ShouldEndWith("autostash");
    }

    [Fact]
    public async Task AStashWithAFileThatIsNotWhereItWas_IsKept()
    {
        _repository.Git("config", "merge.directoryRenames", "true");
        CreateBranches(ExceptImages, moves: true);
        _repository.WriteFile("assets/new.png", Changed);
        _repository.Git("add", "assets/new.png");
        _repository.Git("stash", "push", "--quiet");
        _repository.Git("merge", "--quiet", "topic");

        var failure = await Should.ThrowAsync<StashNotDroppedException>(PopAsync);

        failure.Message.ShouldContain("git applied the stash, but 'assets/new.png' is not in the folder. The stash is still in the list.");
        Read("static/new.png").ShouldBe(Changed);
        _repository.Git("stash", "list").ShouldNotBeEmpty();
    }

    /// <summary>A hook adds the attributes, which nobody can know before the write.</summary>
    [Theory]
    [InlineData("merge")]
    [InlineData("rebase")]
    public async Task ChangesThatCameBackDamaged_AreInAStashToo(string operation)
    {
        CreateBranches(attributes: null);
        _repository.WriteHook(operation == "merge" ? "post-merge" : "post-rewrite", "#!/bin/sh\n" + CallAllText);
        _repository.WriteFile(Image, Changed);
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await ShouldBeDamagedAsync(() => StartAsync(operation, repository));

        (await StatusService.DetectOperationAsync(repository, Token)).ShouldBeNull();
    }

    [Theory]
    [MemberData(nameof(Steps))]
    public async Task ChangesThatAStepDamaged_AreInAStashToo(string operation, string step)
    {
        Stop(operation, attributes: null);
        _repository.WriteHook("reference-transaction", $"#!/bin/sh\ncat > .git/updates\n[ \"$1\" = committed ] || exit 0\n{CallAllText}");
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await ShouldBeDamagedAsync(() => EndAsync(step, repository));

        (await StatusService.DetectOperationAsync(repository, Token)).ShouldBeNull();
    }

    /// <summary>git changes the line endings of a text on purpose, and those of the others only when they are line feeds alone.</summary>
    [Theory]
    [InlineData("merge")]
    [InlineData("rebase")]
    public async Task ChangesThatGitDoesNotDamage_ComeBackWithoutAWord(string operation)
    {
        byte[] returns = [0, 0x0D, 0x0A, 1, 0x0D, 0x0A, 0];
        _repository.Git("config", "filter.windows.smudge", "sed 's/$/\\r/'");
        _repository.Git("config", "filter.windows.clean", "tr -d '\\r'");
        _repository.WriteFile("filtered.dat", "0\u0001\n").WriteFile("returns.bin", [0]).WriteFile("text.txt", "text\n");
        CreateBranches(attributes: null, theirs: "* text\n*.dat -text filter=windows\n");
        _repository.WriteFile("filtered.dat", "0\u0001\u0002\n1\u0001\u0002\n").WriteFile("returns.bin", returns).WriteFile("text.txt", "mine\n");
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StartAsync(operation, repository);

        Read("returns.bin").ShouldBe(returns);
        File.ReadAllText(_repository.FullPath("text.txt")).ShouldBe("mine\r\n");
        File.ReadAllText(_repository.FullPath("filtered.dat")).ShouldBe("0\u0001\u0002\r\n1\u0001\u0002\r\n");
        _repository.Git("stash", "list").ShouldBeEmpty();
    }

    /// <summary>The write is done then, so it must not look as if nothing had happened.</summary>
    [Theory]
    [InlineData("merge", "git")]
    [InlineData("rebase", "git")]
    [InlineData("merge", "time")]
    [InlineData("merge", "disk")]
    [InlineData("rebase", "rights")]
    public async Task ChangesThatCannotBeCompared_StayInAStash(string operation, string cause)
    {
        Exception broken = cause switch
        {
            "git" => new GitCommandFailedException("git diff", 128, "fatal: broken\n"),
            "time" => new GitTimeoutException("git diff did not finish."),
            "disk" => new IOException("The disk is broken."),
            _ => new UnauthorizedAccessException("The file cannot be read."),
        };
        CreateBranches(attributes: null);
        _repository.WriteFile(Image, Changed);
        var runner = FailsAfter(operation, "diff", broken);
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path, runner);

        var failure = await Should.ThrowAsync<ChangesPutAsideException>(() => StartAsync(operation, repository, writer: Writers.CreateTrusting(runner: runner)));

        failure.Message.ShouldContain("git brought back the changes that it had put aside, but Burl could not compare them with what they were: ");
        failure.Message.ShouldContain("The newest stash, 'autostash', has them too.");
        Read(Image).ShouldBe(Changed);
        ShouldBeInAStash(Changed);
        _repository.TryGit("merge-base", "--is-ancestor", "topic", "HEAD").ExitCode.ShouldBe(0);
    }

    [Fact]
    public async Task DamageBeforeAFailureOfGit_IsReportedWithIt()
    {
        CreateBranches(attributes: null);
        _repository.WriteHook("post-merge", "#!/bin/sh\n" + CallAllText);
        _repository.WriteFile(Image, Changed);
        var runner = new AlteredGitRunner(Runners.Create(), (request, result) => IsCommand(request, "merge") ? result with { ExitCode = 2, StandardError = result.StandardError + "fatal: broken\n" } : result);
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path, runner);

        var failure = await Should.ThrowAsync<BinaryAsTextException>(() => StartAsync("merge", repository, writer: Writers.CreateTrusting(runner: runner)));

        failure.Damage.ShouldBe(BinaryDamage.BroughtBack);
        failure.InnerException.ShouldNotBeNull();
        ShouldBeInAStash(Changed);
    }

    /// <summary>git 2.30 writes no file outside the sparse checkout, says that all went well and deletes the stash.</summary>
    [Fact]
    public async Task AStashOfAFileOutsideTheSparseCheckout_IsNotLost()
    {
        CreateBranches(attributes: null);
        _repository.WriteFile(Image, Changed).WriteFile("inside/file.txt", "inside\n");
        _repository.Git("stash", "push", "--quiet");
        _repository.Git("sparse-checkout", "init", "--cone");
        _repository.Git("sparse-checkout", "set", "inside");
        File.Exists(_repository.FullPath(Image)).ShouldBeFalse();

        var failure = await Record.ExceptionAsync(PopAsync);

        if (File.Exists(_repository.FullPath(Image)))
        {
            failure.ShouldBeNull();
            Read(Image).ShouldBe(Changed);
            return;
        }

        failure.ShouldBeOfType<StashNotDroppedException>().Message.ShouldContain("git applied the stash, but 'assets/logo.png' is not in the folder. The stash is still in the list.");
        ShouldBeInAStash(Changed);
    }

    [Fact]
    public async Task AStashThatCannotBeCompared_IsKept()
    {
        CreateBranches(attributes: null);
        _repository.WriteFile(Image, Changed);
        _repository.Git("stash", "push", "--quiet");
        _repository.WriteFile(".gitattributes", AllText).Commit("All files are text");
        var runner = FailsAfter("stash apply", "check-attr", new GitCommandFailedException("git check-attr", 128, "fatal: broken\n"));

        var failure = await Should.ThrowAsync<StashNotDroppedException>(() => PopAsync(runner));

        failure.Message.ShouldContain("git applied the stash, but Burl could not compare it with the files. The stash is still in the list.");
        ShouldBeInAStash(Changed);
    }

    /// <summary>What to do is a part of the message, so it has to end with the files as they were.</summary>
    [Theory]
    [InlineData("merge")]
    [InlineData("rebase")]
    public async Task TheAdviceAfterTheDamage_BringsAllFilesBack(string operation)
    {
        CreateBranches(attributes: null);
        _repository.WriteHook(operation == "merge" ? "post-merge" : "post-rewrite", "#!/bin/sh\n" + CallAllText);
        _repository.WriteFile(Image, Changed).WriteFile("new.png", Changed);
        _repository.Git("add", "new.png");
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var failure = await Should.ThrowAsync<BinaryAsTextException>(() => StartAsync(operation, repository));
        failure.Paths.ShouldBe([Image, "new.png"]);
        failure.Message.ShouldEndWith("Add a line such as '*.png -text' at the end of .git/info/attributes, discard the changes in the folder and apply the stash.");

        File.SetLastWriteTimeUtc(_repository.FullPath("new.png"), DateTime.UtcNow.AddHours(-1));
        _repository.TryGit("update-index", "-q", "--refresh");
        _repository.WriteFile(".git/info/attributes", "* text\n*.png -text\n");
        await DiscardAsync(repository, Image, "new.png");
        Read("new.png").ShouldNotBe(Changed);
        var unseen = await Should.ThrowAsync<StashNotDroppedException>(PopAsync);

        unseen.Message.ShouldEndWith("Look at the file, and delete the stash when it is right. Otherwise delete the file in the folder and discard its deletion: git writes it again then.");
        Read(Image).ShouldBe(Changed);
        ShouldBeInAStash(Changed);

        _repository.DeleteFile("new.png");
        await DiscardAsync(repository, "new.png");

        Read("new.png").ShouldBe(Changed);
    }

    /// <summary>The new file is staged as it was, so git writes nothing, and takes the damaged one in the folder for the same.</summary>
    [Fact]
    public async Task AStashOfAFileThatIsStillDamaged_IsKept()
    {
        CreateBranches(attributes: null);
        _repository.WriteHook("post-merge", "#!/bin/sh\n" + CallAllText);
        _repository.WriteFile("new.png", Changed);
        _repository.Git("add", "new.png");
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        await Should.ThrowAsync<BinaryAsTextException>(() => StartAsync("merge", repository));

        var failure = await Should.ThrowAsync<StashNotDroppedException>(PopAsync);

        failure.Message.ShouldContain("'new.png' has other line endings in the folder than in the stash, and git does not see that. The stash is still in the list.");
        failure.Message.ShouldEndWith("Otherwise add a line such as '*.png -text' at the end of .git/info/attributes, delete the file in the folder and discard its deletion: git writes it again then.");
        _repository.Git("stash", "list").ShouldEndWith("autostash");

        _repository.WriteFile(".git/info/attributes", "* text\n*.png -text\n").DeleteFile("new.png");
        await DiscardAsync(repository, "new.png");
        await PopAsync();

        Read("new.png").ShouldBe(Changed);
        _repository.Git("stash", "list").ShouldBeEmpty();
    }

    /// <summary>There <c>.git</c> is a file.</summary>
    [Fact]
    public async Task InALinkedWorktree_TheMessageNamesTheFileThatCounts()
    {
        LeaveLineFeedsAlone();
        CreateBranches(AllText, conflicts: true);
        var tree = _repository.FullPath("tree");
        _repository.Git("worktree", "add", "--quiet", "-b", "side", tree);
        File.WriteAllBytes(Path.Combine(tree, Image), Changed);
        GitCli.Run(tree, null, "rebase", "topic").ExitCode.ShouldBe(1);
        _repository.Git("config", "core.autocrlf", "true");
        await using var repository = await Infrastructure.Repositories.OpenAsync(tree);

        var failure = await Should.ThrowAsync<BinaryAsTextException>(() => EndAsync("abort", repository));

        var attributes = _repository.FullPath(".git/info/attributes");
        failure.Message.ShouldContain($"at the end of {attributes}, then try again.");
        _repository.WriteFile(".git/info/attributes", "*.png -text\n");
        await EndAsync("abort", repository);
        File.ReadAllBytes(Path.Combine(tree, Image)).ShouldBe(Changed);
    }

    private void LeaveLineFeedsAlone()
    {
        _repository.Git("config", "core.autocrlf", "false");
        _repository.Git("config", "core.eol", "lf");
    }

    /// <summary>Creates <c>main</c>, which is checked out, and <c>topic</c>, with a commit each after a common one.</summary>
    /// <param name="attributes">What both have in <c>.gitattributes</c>; null for no such file.</param>
    /// <param name="mine">What a commit of <c>main</c> before that writes there.</param>
    /// <param name="last">What a commit of <c>main</c> after that writes there.</param>
    /// <param name="theirs">What the commit of <c>topic</c> writes there.</param>
    /// <param name="moves">Whether <c>topic</c> renames the folder of the image.</param>
    /// <param name="conflicts">Whether both change the same file.</param>
    private void CreateBranches(string? attributes, string? mine = null, string? last = null, string? theirs = null, bool moves = false, bool conflicts = false)
    {
        WriteAttributes(attributes);
        _repository.WriteFile("a.txt", "a\n").WriteFile(Image, Old).Commit("First");
        _repository.Git("switch", "--quiet", "--create", "topic");
        WriteAttributes(theirs);
        if (moves)
        {
            _repository.Git("mv", "assets", "static");
        }

        _repository.WriteFile(conflicts ? "a.txt" : "topic.txt", "theirs\n").Commit("Theirs");
        _repository.Git("switch", "--quiet", "main");
        if (mine is not null)
        {
            _repository.WriteFile(".gitattributes", mine).Commit("My attributes");
        }

        _repository.WriteFile(conflicts ? "a.txt" : "mine.txt", "ours\n").Commit("Mine");
        if (last is not null)
        {
            _repository.WriteFile(".gitattributes", last).Commit("My attributes");
        }

        void WriteAttributes(string? content)
        {
            if (content is not null)
            {
                _repository.WriteFile(".gitattributes", content);
            }
        }
    }

    /// <summary>Stops at a conflict, resolved now, while the changes of the user are put aside.</summary>
    private void Stop(string operation, string? attributes, string? mine = null, string? last = null, string? theirs = null, string? uncommitted = null, byte[]? image = null)
    {
        CreateBranches(attributes, mine, last, theirs, conflicts: true);
        _repository.WriteFile(Image, image ?? Changed);
        if (uncommitted is not null)
        {
            _repository.WriteFile(".gitattributes", uncommitted);
        }

        _repository.TryGit([.. operation.Split(' '), "topic"]).ExitCode.ShouldBe(1);
        Read(Image).ShouldBe(Old);
        Resolve();
    }

    private void Resolve()
    {
        _repository.WriteFile("a.txt", "resolved\n");
        _repository.Git("add", "a.txt");
    }

    private void Follow(TestRepository source)
    {
        _repository.Git("remote", "add", "origin", new Uri(source.Path).AbsoluteUri);
        _repository.Git("fetch", "--quiet", "origin");
        _repository.Git("reset", "--quiet", "--hard", "origin/main");
        _repository.Git("branch", "--quiet", "--set-upstream-to", "origin/main");
    }

    private static Task<OperationOutcome> StartAsync(string operation, RepositoryContext repository, string other = "refs/heads/topic", RepositoryWriter? writer = null) => operation == "merge"
        ? OperationService.MergeAsync(writer ?? Writers.CreateTrusting(), repository, "main", other, Timeout, Token)
        : OperationService.RebaseAsync(writer ?? Writers.CreateTrusting(), repository, "main", other, Timeout, Token);

    private static Task<PullResult> PullAsync(RepositoryContext repository, PullMode mode) =>
        RemoteService.PullAsync(Writers.CreateTrusting(), repository, "main", mode, progress: null, Timeout, Token);

    private Task EndAsync(string step, RepositoryContext repository) => step switch
    {
        "abort" => OperationSteps.AbortAsync(Writers.CreateTrusting(), _backups.Store, repository, withoutBackup: false, Token),
        "continue" => OperationSteps.ContinueAsync(Writers.CreateTrusting(), repository, Timeout, Token),
        "skip" => OperationSteps.SkipAsync(Writers.CreateTrusting(), _backups.Store, repository, withoutBackup: false, Timeout, Token),
        _ => OperationSteps.CommitAsync(Writers.CreateTrusting(), repository, "main", "Merge", Timeout, Token),
    };

    private Task<DiscardResult> DiscardAsync(RepositoryContext repository, params string[] paths) =>
        DiscardService.DiscardAsync(Writers.CreateTrusting(), _backups.Store, repository, paths, withoutBackup: false, Token);

    private Task PopAsync() => PopAsync(Runners.Create());

    private async Task PopAsync(IGitRunner runner)
    {
        await using var repository = await Infrastructure.Repositories.OpenAsync(_repository.Path, runner);
        await StashWriteService.ApplyAsync(Writers.CreateTrusting(runner: runner), repository, _repository.Git("rev-parse", "stash@{0}"), pop: true, restoreIndex: false, Token);
    }

    private byte[] Read(string path) => File.ReadAllBytes(_repository.FullPath(path));

    private async Task ShouldBeBackAsync(RepositoryContext repository)
    {
        Read(Image).ShouldBe(Changed);
        (await StatusService.DetectOperationAsync(repository, Token)).ShouldBeNull();
        _repository.Git("stash", "list").ShouldBeEmpty();
    }

    private async Task ShouldBeDamagedAsync(Func<Task> action)
    {
        var failure = await Should.ThrowAsync<BinaryAsTextException>(action);
        failure.Damage.ShouldBe(BinaryDamage.BroughtBack);
        failure.Paths.ShouldBe([Image]);
        failure.Message.ShouldContain("The newest stash, 'autostash', has the changes as they were.");
        Read(Image).ShouldNotBe(Changed);
        _repository.Git("stash", "list").ShouldEndWith("autostash");
        ShouldBeInAStash(Changed);
    }

    private void ShouldBeInAStash(byte[] image)
    {
        _repository.WriteFile(".git/content", image);
        _repository.Git("rev-parse", $"stash@{{0}}:{Image}").ShouldBe(_repository.Git("hash-object", "--no-filters", ".git/content"));
    }

    /// <summary>Lets the command that compares the files fail once git has run the write.</summary>
    private static AlteredGitRunner FailsAfter(string write, string read, Exception failure)
    {
        var isWritten = false;
        return new AlteredGitRunner(Runners.Create(), (request, result) =>
        {
            isWritten |= IsCommand(request, write);
            return isWritten && IsCommand(request, read) ? throw failure : result;
        });
    }

    private static bool IsCommand(GitRequest request, string command) => string.Join(' ', request.Arguments).StartsWith(command + ' ', StringComparison.Ordinal);

    /// <summary>Changes what git says after it has run.</summary>
    private sealed class AlteredGitRunner(IGitRunner inner, Func<GitRequest, GitResult, GitResult> alter) : IGitRunner
    {
        public async Task<GitResult> RunAsync(GitRequest request, CancellationToken cancellationToken) => alter(request, await inner.RunAsync(request, cancellationToken));

        public Task<GitResult> RunStreamingAsync(GitRequest request, Func<Stream, CancellationToken, Task> readOutput, CancellationToken cancellationToken) =>
            inner.RunStreamingAsync(request, readOutput, cancellationToken);

        public Task<GitResult> RunInteractiveAsync(GitRequest request, Func<Stream, Stream, CancellationToken, Task> session, CancellationToken cancellationToken) =>
            inner.RunInteractiveAsync(request, session, cancellationToken);
    }
}
