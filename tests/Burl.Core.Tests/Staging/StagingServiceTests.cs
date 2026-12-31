using Burl.Core.Git;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Trust;
using Burl.Core.Writing;
using Burl.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Burl.Core.Tests.Staging;

public sealed class StagingServiceTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly IRepositoryTrustStore _store = Substitute.For<IRepositoryTrustStore>();

    public StagingServiceTests()
    {
        _repository.WriteFile("a.txt", "a\n").WriteFile("b.txt", "b\n").WriteFile("dir/c.txt", "c\n");
        _repository.Commit("Initial");
    }

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private RepositoryWriter Writer => Writers.Create(_store);

    [Fact]
    public async Task StageAsync_StagesChangesDeletionsAndNewFilesAsInTheWorkingTree()
    {
        _repository.WriteFile("a.txt", "changed\n").DeleteFile("b.txt").WriteFile("new/one.txt", "1\n").WriteFile("new/two.txt", "2\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StagingService.StageAsync(Writer, context, ["a.txt", "b.txt", "new/"], Token);

        Status().ShouldBe(["M  a.txt", "D  b.txt", "A  new/one.txt", "A  new/two.txt"]);
    }

    [Fact]
    public async Task StageAsync_StagesBothSidesOfARename()
    {
        _repository.Git("mv", "dir/c.txt", "dir/d.txt");
        _repository.Git("reset", "--quiet");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StagingService.StageAsync(Writer, context, ["dir/c.txt", "dir/d.txt"], Token);

        Status().ShouldBe(["R  dir/c.txt -> dir/d.txt"]);
    }

    [Fact]
    public async Task StageAsync_KeepsAScriptExecutableInARepositoryOfGitOnLinux()
    {
        _repository.WriteFile("run.sh", "echo one\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(_repository.FullPath("run.sh"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        _repository.Git("add", "run.sh");
        _repository.Git("update-index", "--chmod=+x", "run.sh");
        _repository.Git("commit", "--quiet", "--message", "Add a script");
        _repository.Git("config", "core.fileMode", "true");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        (await StatusService.GetStatusAsync(context, Token)).Changes.ShouldBe(new ChangeCounts(0, 0, 0, 0));
        _repository.WriteFile("run.sh", "echo two\n").WriteFile("a.txt", "changed\n");

        await StagingService.StageAsync(Writer, context, ["a.txt", "run.sh"], Token);

        _repository.Git("diff", "--cached", "--raw", "--abbrev=7", "--", "run.sh").ShouldStartWith(":100755 100755 ");
    }

    [Fact]
    public async Task StageAsync_TakesPathsLiterally()
    {
        _repository.WriteFile("[a].txt", "bracket\n").WriteFile("a.txt", "changed\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StagingService.StageAsync(Writer, context, ["[a].txt"], Token);

        Status().ShouldBe(["A  [a].txt", " M a.txt"]);
    }

    [Fact]
    public async Task StageAsync_LeavesOutPathsThatAreGone()
    {
        _repository.WriteFile("a.txt", "changed\n").DeleteFile("b.txt").WriteFile("new/one.txt", "1\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StagingService.StageAsync(Writer, context, ["gone.txt", "a.txt", "b.txt", "gone/", "new/", "a.txt.orig"], Token);

        Status().ShouldBe(["M  a.txt", "D  b.txt", "A  new/one.txt"]);
    }

    [Fact]
    public async Task StageAsync_DoesNothingWhenAllPathsAreGone()
    {
        _repository.WriteFile("a.txt", "changed\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StagingService.StageAsync(Writer, context, ["gone.txt"], Token);

        Status().ShouldBe([" M a.txt"]);
    }

    [Fact]
    public async Task StageAsync_ReportsAFailureThatIsNotAboutAPathThatIsGone()
    {
        _repository.WriteFile(".gitignore", "*.log\n").WriteFile("ignored.log", "log\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failed = await Should.ThrowAsync<GitRefusedException>(() => StagingService.StageAsync(Writer, context, ["gone.txt", "ignored.log"], Token));

        failed.Output.ShouldContain("ignored.log");
    }

    [Fact]
    public async Task StageAsync_StagesFilesOutsideOfASparseCheckout()
    {
        Assert.SkipUnless(InstalledGit.Version >= new GitVersion(2, 35, 0), "Older git sets sparse checkouts up in another way.");
        _repository.WriteFile("other/d.txt", "d\n");
        _repository.Commit("Other");
        _repository.Git("sparse-checkout", "set", "--cone", "dir");
        _repository.WriteFile("other/d.txt", "changed\n").WriteFile("other/new.txt", "new\n").WriteFile("dir/c.txt", "changed\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StagingService.StageAsync(Writer, context, ["gone.txt", "other/d.txt", "other/new.txt", "dir/c.txt"], Token);

        Status().ShouldBe(["M  dir/c.txt", "M  other/d.txt", "A  other/new.txt"]);
    }

    [Fact]
    public async Task ManyPathsAreStagedUnstagedAndDiscardedAtOnce()
    {
        var directory = "directory-" + new string('d', 60);
        var paths = Enumerable.Range(0, 600).Select(number => $"{directory}/file-{number:D4}.txt").ToList();
        paths.Sum(path => path.Length).ShouldBeGreaterThan(32_767);
        foreach (var path in paths)
        {
            _repository.WriteFile(path, "new\n");
        }

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StagingService.StageAsync(Writer, context, paths, Token);
        Status().Count(line => line.StartsWith("A ", StringComparison.Ordinal)).ShouldBe(paths.Count);

        await StagingService.UnstageAsync(Writer, context, paths, Token);
        Status().ShouldAllBe(line => line.StartsWith("??", StringComparison.Ordinal));

        var state = Directory.CreateTempSubdirectory("burl-discarded-");
        try
        {
            var backups = new DiscardBackupStore(Options.Create(new DiscardBackupOptions { Directory = state.FullName }), TimeProvider.System, NullLogger<DiscardBackupStore>.Instance);
            var discarded = await DiscardService.DiscardAsync(Writer, backups, context, paths, withoutBackup: false, Token);
            discarded.Paths.ShouldBe(paths, ignoreOrder: true);
        }
        finally
        {
            state.Delete(recursive: true);
        }

        Directory.Exists(_repository.FullPath(directory)).ShouldBeFalse();
    }

    [Theory]
    [InlineData("nothing else")]
    [InlineData("untracked file")]
    [InlineData("untracked file selected")]
    [InlineData("change not selected")]
    [InlineData("file to be added")]
    [InlineData("file renamed and to be added")]
    [InlineData("conflict")]
    public async Task AThousandPathsAreStagedAndUnstagedLikeOne(string besides)
    {
        var paths = Enumerable.Range(0, 1_000).Select(number => $"many/{number:D4}.txt").ToList();
        paths.ForEach(path => _repository.WriteFile(path, "1\n"));
        _repository.Commit("Many");
        if (besides == "conflict")
        {
            _repository.Git("switch", "--quiet", "--create", "topic");
            _repository.WriteFile("a.txt", "theirs\n").Commit("Theirs");
            _repository.Git("switch", "--quiet", "main");
            _repository.WriteFile("a.txt", "ours\n").Commit("Ours");
            _repository.TryGit("merge", "topic").ExitCode.ShouldNotBe(0);
        }

        paths.ForEach(path => _repository.WriteFile(path, "2\n"));
        _repository.DeleteFile(paths[7]);
        string[] rest = besides switch
        {
            "untracked file" or "untracked file selected" => ["?? new.txt"],
            "change not selected" => [" M a.txt"],
            "file to be added" => [" A new.txt"],
            "file renamed and to be added" => [" R a.txt -> renamed.txt"],
            "conflict" => ["UU a.txt"],
            _ => [],
        };
        if (rest is ["?? new.txt"])
        {
            _repository.WriteFile("new.txt", "new\n");
        }
        else if (rest is [" M a.txt"])
        {
            _repository.WriteFile("a.txt", "changed\n");
        }
        else if (rest is [" A new.txt"])
        {
            _repository.WriteFile("new.txt", "new\n").Git("add", "--intent-to-add", "new.txt");
        }
        else if (rest is [" R a.txt -> renamed.txt"])
        {
            File.Move(_repository.FullPath("a.txt"), _repository.FullPath("renamed.txt"));
            _repository.Git("add", "--intent-to-add", "renamed.txt");
        }

        IReadOnlyList<string> selected = besides == "untracked file selected" ? [.. paths, "new.txt"] : paths;
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        IReadOnlyList<string>? command = besides switch
        {
            "nothing else" or "untracked file" => ["add", "--update"],
            "untracked file selected" => ["add", "--all"],
            _ => null,
        };
        (await EveryChange.StageCommandAsync(context, selected, Token)).ShouldBe(command);
        await StagingService.StageAsync(Writer, context, selected, Token);
        var staged = Status();
        staged.Count(line => line.StartsWith("M  many/", StringComparison.Ordinal)).ShouldBe(999);
        staged.ShouldContain("D  many/0007.txt");
        staged.Where(line => !line.Contains("many/", StringComparison.Ordinal)).ShouldBe(selected == paths ? rest : ["A  new.txt"]);

        (await EveryChange.IsStagedAsync(context, selected, Token)).ShouldBe(besides is not ("conflict" or "file to be added" or "file renamed and to be added"));
        await StagingService.UnstageAsync(Writer, context, selected, Token);
        var unstaged = Status();
        unstaged.Count(line => line.StartsWith(" M many/", StringComparison.Ordinal)).ShouldBe(999);
        unstaged.ShouldContain(" D many/0007.txt");
        unstaged.Where(line => !line.Contains("many/", StringComparison.Ordinal)).ShouldBe(rest);
    }

    [Fact]
    public async Task StageAsync_StagesASubmoduleThatGitIgnoresButNoIgnoredFiles()
    {
        using var library = TestRepository.Create();
        library.WriteFile("lib.txt", "one\n").Commit("Library");
        _repository.Git("-c", "protocol.file.allow=always", "submodule", "add", "--quiet", library.Path, "lib");
        _repository.Git("config", "--file", ".gitmodules", "submodule.lib.ignore", "all");
        _repository.WriteFile(".gitignore", "*.log\n").Commit("Add the library");
        GitCli.Expect(_repository.FullPath("lib"), null, "commit", "--quiet", "--allow-empty", "--message", "Two");
        _repository.WriteFile("new/a.txt", "a\n").WriteFile("new/a.log", "log\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StagingService.StageAsync(Writer, context, ["lib", "new"], Token);

        _repository.Git("diff", "--cached", "--name-only", "--ignore-submodules=none").Split('\n').ShouldBe(["lib", "new/a.txt"]);
    }

    [Fact]
    public async Task UnstageAsync_PutsTheIndexBackToHeadAndKeepsTheWorkingTree()
    {
        _repository.WriteFile("a.txt", "changed\n").WriteFile("new.txt", "new\n");
        _repository.Git("add", "--all");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StagingService.UnstageAsync(Writer, context, ["a.txt", "new.txt"], Token);

        Status().ShouldBe([" M a.txt", "?? new.txt"]);
        File.ReadAllText(_repository.FullPath("a.txt")).ShouldBe("changed\n");
    }

    [Fact]
    public async Task UnstageAsync_WorksBeforeTheFirstCommit()
    {
        using var empty = TestRepository.Create();
        empty.WriteFile("first.txt", "1\n");
        empty.Git("add", "--all");
        await using var context = await Infrastructure.Repositories.OpenAsync(empty.Path);

        await StagingService.UnstageAsync(Writer, context, ["first.txt"], Token);

        empty.Git("status", "--porcelain").ShouldBe("?? first.txt");
    }

    [Theory]
    [InlineData("a.txt", "a.txt")]
    [InlineData("new.txt", "new.txt")]
    [InlineData("sub/new.txt", "sub")]
    [InlineData("a.txt", "b.txt", "a.txt")]
    public async Task UnstageAsync_KeepsWhatIsStagedOfADeletedFile(string file, params string[] paths)
    {
        _repository.WriteFile("b.txt", "changed\n").WriteFile(file, "only copy\n");
        _repository.Git("add", "--all");
        _repository.DeleteFile(file);
        var before = Status();
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<FilesInTheWayException>(() => StagingService.UnstageAsync(Writer, context, paths, Token));

        refused.Paths.ShouldBe([file]);
        Status().ShouldBe(before);
        _repository.Git("show", ":" + file).ShouldBe("only copy");
    }

    [Fact]
    public async Task UnstageAsync_KeepsWhatIsStagedOfADeletedFileBeforeTheFirstCommit()
    {
        using var empty = TestRepository.Create();
        empty.WriteFile("first.txt", "1\n").Git("add", "--all");
        empty.DeleteFile("first.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(empty.Path);

        await Should.ThrowAsync<FilesInTheWayException>(() => StagingService.UnstageAsync(Writer, context, ["first.txt"], Token));

        empty.Git("status", "--porcelain").ShouldBe("AD first.txt");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnstageAsync_KeepsAStagedFileInPlaceOfAFolderThatComesBack(bool isDeleted)
    {
        _repository.DeleteFile("dir/c.txt");
        Directory.Delete(_repository.FullPath("dir"));
        _repository.WriteFile("dir", "only copy\n").Git("add", "--all");
        if (isDeleted)
        {
            _repository.DeleteFile("dir");
        }

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var unstage = () => StagingService.UnstageAsync(Writer, context, ["dir/c.txt"], Token);

        if (isDeleted)
        {
            (await Should.ThrowAsync<FilesInTheWayException>(unstage)).Paths.ShouldBe(["dir"]);
            _repository.Git("show", ":dir").ShouldBe("only copy");
        }
        else
        {
            await unstage();
            File.ReadAllText(_repository.FullPath("dir")).ShouldBe("only copy\n");
        }
    }

    [Fact]
    public async Task UnstageAsync_KeepsAStagedFileWithAFolderInItsPlace()
    {
        _repository.WriteFile("new", "only copy\n").Git("add", "--all");
        _repository.DeleteFile("new").WriteFile("new/other.txt", "other\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<FilesInTheWayException>(() => StagingService.UnstageAsync(Writer, context, ["new"], Token));

        _repository.Git("show", ":new").ShouldBe("only copy");
    }

    [Fact]
    public async Task UnstageAsync_TakesOtherFilesAndDeletionsBesideADeletedOne()
    {
        _repository.WriteFile("new.txt", "only copy\n").WriteFile("a.txt", "staged\n").DeleteFile("b.txt");
        _repository.Git("add", "--all");
        _repository.DeleteFile("new.txt").WriteFile("a.txt", "changed since\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StagingService.UnstageAsync(Writer, context, ["a.txt", "b.txt"], Token);

        Status().ShouldBe([" M a.txt", " D b.txt", "AD new.txt"]);
    }

    /// <summary>A file outside of a sparse checkout has the second mark.</summary>
    [Theory]
    [InlineData("--assume-unchanged")]
    [InlineData("--skip-worktree")]
    public async Task UnstageAsync_KeepsWhatIsStagedOfAMissingFileThatGitDoesNotShow(string mark)
    {
        _repository.WriteFile("dir/c.txt", "only copy\n").Git("add", "--all");
        _repository.Git("update-index", mark, "dir/c.txt");
        _repository.DeleteFile("dir/c.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        foreach (var path in (string[])["dir/c.txt", "dir"])
        {
            var refused = await Should.ThrowAsync<FilesInTheWayException>(() => StagingService.UnstageAsync(Writer, context, [path], Token));
            refused.Paths.ShouldBe(["dir/c.txt"]);
            refused.Kind.ShouldBe(InTheWay.StagedAndNotShown);
        }

        _repository.Git("show", ":dir/c.txt").ShouldBe("only copy");
    }

    [Fact]
    public async Task StageAsync_KeepsAStagedFileInItsPlaceThatGitDoesNotShow()
    {
        _repository.WriteFile("new", "only copy\n").Git("add", "--all");
        _repository.Git("update-index", "--assume-unchanged", "new");
        _repository.DeleteFile("new").WriteFile("new/x.txt", "other\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<FilesInTheWayException>(() => StagingService.StageAsync(Writer, context, ["new/x.txt"], Token))).Paths.ShouldBe(["new"]);

        _repository.Git("show", ":new").ShouldBe("only copy");
    }

    [Theory]
    [InlineData("b.txt", "moved.txt")]
    [InlineData("dir/c.txt", "c.txt", "c.txt", "dir/c.txt")]
    public async Task UnstageAsync_TakesADeletedFileWhoseContentIsInTheLastCommit(string from, string to, params string[] paths)
    {
        _repository.Git("mv", from, to);
        _repository.DeleteFile(to);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StagingService.UnstageAsync(Writer, context, paths.Length > 0 ? paths : [to], Token);

        _repository.Git("ls-files", "--", to).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("new", "new/x.txt", "new/x.txt")]
    [InlineData("new/x.txt", "new", "new")]
    [InlineData("new/deep/x.txt", "new", "a.txt", "new")]
    public async Task StageAsync_KeepsAnotherStagedFileInItsPlace(string staged, string file, params string[] paths)
    {
        _repository.WriteFile(staged, "only copy\n").Git("add", "--all");
        _repository.DeleteFile(staged);
        if (staged != "new")
        {
            Directory.Delete(_repository.FullPath("new"), recursive: true);
        }

        _repository.WriteFile(file, "other\n").WriteFile("a.txt", "changed\n");
        var before = _repository.Git("ls-files", "--stage");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<FilesInTheWayException>(() => StagingService.StageAsync(Writer, context, paths, Token));

        refused.Paths.ShouldBe([staged]);
        refused.Kind.ShouldBe(InTheWay.StagedInPlace);
        _repository.Git("ls-files", "--stage").ShouldBe(before);

        await StagingService.StageAsync(Writer, context, [.. paths, staged], Token);

        _repository.Git("show", ":" + file).ShouldBe("other");
        _repository.Git("ls-files").Split('\n').ShouldNotContain(staged);
    }

    [Fact]
    public async Task StageAsync_StagesAFolderWithADeletedFile()
    {
        _repository.WriteFile("dir/new.txt", "new\n").Git("add", "--all");
        _repository.DeleteFile("dir/new.txt").WriteFile("dir/c.txt", "changed\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StagingService.StageAsync(Writer, context, ["dir/"], Token);

        Status().ShouldBe(["M  dir/c.txt"]);
    }

    [Fact]
    public async Task ADeletedFileWithStagedChangesIsGivenUpByStagingTheDeletion()
    {
        _repository.WriteFile("a.txt", "staged\n").WriteFile("new.txt", "new\n").Git("add", "--all");
        _repository.DeleteFile("a.txt").DeleteFile("new.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StagingService.StageAsync(Writer, context, ["a.txt", "new.txt"], Token);
        Status().ShouldBe(["D  a.txt"]);

        await StagingService.UnstageAsync(Writer, context, ["a.txt"], Token);
        Status().ShouldBe([" D a.txt"]);
    }

    [Fact]
    public async Task StageAsync_IsRefusedWhileAHookIsNotTrusted()
    {
        WriteHook("pre-commit");
        _repository.WriteFile("a.txt", "changed\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var refused = await Should.ThrowAsync<WritesNotAllowedException>(() => StagingService.StageAsync(Writer, context, ["a.txt"], Token));

        refused.Assessment.WriteCommandSettings.Select(s => s.Key).ShouldBe(["hooks/pre-commit"]);
        Status().ShouldBe([" M a.txt"]);

        _store.IsTrustedAsync(_repository.Path, Arg.Any<CancellationToken>()).Returns(true);
        await StagingService.StageAsync(Writer, context, ["a.txt"], Token);
        Status().ShouldBe(["M  a.txt"]);
    }

    [Fact]
    public async Task StageAsync_SeesAHookAddedAfterTheRepositoryWasOpened()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        context.Trust.AllowsWrites.ShouldBeTrue();
        WriteHook("post-commit");

        await Should.ThrowAsync<WritesNotAllowedException>(() => StagingService.StageAsync(Writer, context, ["a.txt"], Token));
    }

    [Fact]
    public async Task StageAsync_ReportsALockHeldByAnotherProcess()
    {
        _repository.WriteFile("a.txt", "changed\n");
        File.WriteAllText(Path.Combine(_repository.GitDirectory, "index.lock"), string.Empty);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var locked = await Should.ThrowAsync<RepositoryLockedException>(() => StagingService.StageAsync(Writer, context, ["a.txt"], Token));

        locked.Message.ShouldContain("index.lock");
        File.Exists(Path.Combine(_repository.GitDirectory, "index.lock")).ShouldBeTrue();
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData(".git/config")]
    [InlineData("/etc/passwd")]
    public async Task StageAsync_RejectsPathsOutsideTheWorkingTree(string path)
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<InvalidRepositoryPathException>(() => StagingService.StageAsync(Writer, context, [path], Token));
    }

    [Fact]
    public async Task StageAsync_SaysThatARepositoryIsStagedWithoutItsFiles()
    {
        CreateRepositoryInside("lib/tool");
        CreateRepositoryInside("lib/it's known");
        _repository.WriteFile(".gitmodules", "[submodule \"known\"]\n\tpath = lib/it's known\n\turl = ../known.git\n");
        _repository.WriteFile(".gitattributes", "* text\n").WriteFile("lib/logo.png", [0, 0x0D, 0x0A, 0x0A]);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failure = await Should.ThrowAsync<StagedOtherwiseException>(
            () => StagingService.StageAsync(Writer, context, [".gitattributes", ".gitmodules", "lib/"], Token));

        failure.Links.ShouldBe(["lib/tool"]);
        failure.Converted.ShouldBe(["lib/logo.png"]);
        failure.Message.ShouldContain("'*.png -text'");
        failure.Message.ShouldContain("'git submodule add <address> lib/tool'");
        Status().ShouldBe(["A  .gitattributes", "A  .gitmodules", "A  \"lib/it's known\"", "A  lib/logo.png", "A  lib/tool"]);

        _repository.WriteFile("lib/tool/more.txt", "more\n");
        _repository.Git("-C", "lib/tool", "add", "--all");
        _repository.Git("-C", "lib/tool", "commit", "--quiet", "--message", "More");
        await StagingService.StageAsync(Writer, context, ["lib/tool"], Token);
    }

    [Fact]
    public async Task StageAsync_LeavesOutFilesThatAreOneFileOnTheDisk()
    {
        SkipUnlessLetterCaseIsIgnored();
        AddToIndex("Read.txt", "upper\n");
        AddToIndex("read.txt", "lower\n");
        AddToIndex("Dir/x.txt", "upper\n");
        AddToIndex("dir/x.txt", "lower\n");
        _repository.Git("commit", "--quiet", "--message", "Names that differ in letter case");
        var stored = Index("*ead.txt", "*ir/x.txt");
        _repository.WriteFile("Read.txt", "changed\n").WriteFile("dir/x.txt", "changed\n").WriteFile("a.txt", "changed\n").WriteFile("new.txt", "new\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failure = await Should.ThrowAsync<StagedOtherwiseException>(
            () => StagingService.StageAsync(Writer, context, ["a.txt", "read.txt", "dir/x.txt", "new.txt"], Token));

        failure.LeftOut.Colliding.Paths.ShouldBe(["read.txt", "dir/x.txt"]);
        failure.Message.ShouldStartWith("'read.txt', 'dir/x.txt' are not staged.");
        failure.Message.ShouldContain("so 'Read.txt', 'read.txt' are one file here");
        Status().ShouldContain("M  a.txt");
        Status().ShouldContain("A  new.txt");
        Index("*ead.txt", "*ir/x.txt").ShouldBe(stored);

        _repository.Git("rm", "--quiet", "--cached", "Read.txt");
        await StagingService.StageAsync(Writer, context, ["read.txt"], Token);
        _repository.Git("show", ":read.txt").ShouldBe("changed");
    }

    [Fact]
    public async Task StageAsync_FindsNamesThatAnotherProgramBroughtSinceTheLastTime()
    {
        SkipUnlessLetterCaseIsIgnored();
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        _repository.WriteFile("a.txt", "one\n");
        await StagingService.StageAsync(Writer, context, ["a.txt"], Token);
        AddToIndex("A.txt", "upper\n");
        _repository.WriteFile("a.txt", "two\n");

        (await Should.ThrowAsync<StagedOtherwiseException>(() => StagingService.StageAsync(Writer, context, ["a.txt"], Token)))
            .LeftOut.Colliding.Paths.ShouldBe(["a.txt"]);

        _repository.Git("show", ":a.txt").ShouldBe("one");
        _repository.Git("show", ":A.txt").ShouldBe("upper");
    }

    [Theory]
    [InlineData("# Rules\n")]
    [InlineData("a.txt\n")]
    [InlineData("a.txt\r\n")]
    [InlineData("a\0b")]
    [InlineData("")]
    public async Task StageAsync_LeavesOutALinkWhoseTextIsNoPath(string content)
    {
        CommitLinkAsFile("dir/link", "../a.txt");
        CommitLinkAsFile("other", "b.txt");
        var stored = Index("dir/link", "other");
        _repository.WriteFile("dir/link", content).WriteFile("a.txt", "changed\n").WriteFile("new.txt", "new\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failure = await Should.ThrowAsync<StagedOtherwiseException>(
            () => StagingService.StageAsync(Writer, context, ["a.txt", "dir/link", "other", "new.txt"], Token));

        failure.LeftOut.BrokenLinks.ShouldBe(["dir/link"]);
        failure.LeftOut.Colliding.ShouldBe(CollidingPaths.None);
        failure.Message.ShouldStartWith("'dir/link' is not staged. In the repository it is a link");
        failure.Message.ShouldContain("'git rm --cached dir/link'");
        Index("dir/link", "other").ShouldBe(stored);
        Status().ShouldContain("M  a.txt");
        Status().ShouldContain("A  new.txt");
        (await Should.ThrowAsync<StagedOtherwiseException>(() => StagingService.StageAsync(Writer, context, ["dir"], Token)))
            .LeftOut.BrokenLinks.ShouldBe(["dir"]);
        Index("dir/link", "other").ShouldBe(stored);
    }

    [Fact]
    public async Task StageAsync_LeavesOutALinkWithATextLongerThanAPath()
    {
        CommitLinkAsFile("link", "a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        _repository.WriteFile("link", new string('a', 4096));
        (await Should.ThrowAsync<StagedOtherwiseException>(() => StagingService.StageAsync(Writer, context, ["link"], Token)))
            .LeftOut.BrokenLinks.ShouldBe(["link"]);
        _repository.WriteFile("link", new string('a', 4095));

        await StagingService.StageAsync(Writer, context, ["link"], Token);

        _repository.Git("ls-files", "--stage", "link").ShouldStartWith("120000 ");
        _repository.Git("cat-file", "-s", ":link").ShouldBe("4095");
    }

    [Fact]
    public async Task StageAsync_MakesAnOrdinaryFileOfALinkThatTheIndexHasNoMore()
    {
        CommitLinkAsFile("link", "a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        File.Delete(_repository.FullPath("link"));
        await StagingService.StageAsync(Writer, context, ["link"], Token);
        _repository.WriteFile("link", "# Rules\n");

        await StagingService.StageAsync(Writer, context, ["link"], Token);

        _repository.Git("ls-files", "--stage", "link").ShouldStartWith("100644 ");
        _repository.Git("show", ":link").ShouldBe("# Rules");
    }

    [Fact]
    public async Task StageAsync_FindsLinksThatItStagedItself()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating a link on Windows needs a privilege.");
        _repository.Git("config", "core.symlinks", "false");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        _repository.WriteFile("new.txt", "new\n");
        await StagingService.StageAsync(Writer, context, ["new.txt"], Token);
        File.CreateSymbolicLink(_repository.FullPath("link"), "a.txt");
        await StagingService.StageAsync(Writer, context, ["link"], Token);
        File.Delete(_repository.FullPath("link"));
        _repository.WriteFile("link", "# Rules\n");

        (await Should.ThrowAsync<StagedOtherwiseException>(() => StagingService.StageAsync(Writer, context, ["link"], Token)))
            .LeftOut.BrokenLinks.ShouldBe(["link"]);

        _repository.Git("show", ":link").ShouldBe("a.txt");
    }

    [Fact]
    public async Task StageAsync_TakesALinkThatWasBrokenBefore()
    {
        CommitLinkAsFile("link", "a.txt\n");
        _repository.WriteFile("new.txt", "new\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StagingService.StageAsync(Writer, context, ["link", "new.txt"], Token);

        Status().ShouldBe(["A  new.txt"]);
    }

    [Theory]
    [InlineData("120000", "100644", true)]
    [InlineData("100644", "120000", false)]
    public async Task StageAsync_TakesAConflictForWhatOurVersionIs(string ours, string theirs, bool isLink)
    {
        _repository.Git("config", "core.symlinks", "false");
        AddToIndex("both", "base", theirs);
        var baseTree = _repository.Git("write-tree");
        AddToIndex("both", "theirs", theirs);
        var theirTree = _repository.Git("write-tree");
        AddToIndex("both", "ours", ours);
        _repository.Git("read-tree", "-i", "-m", baseTree, _repository.Git("write-tree"), theirTree);
        _repository.Git("ls-files", "--unmerged").Split('\n').Length.ShouldBe(3);
        _repository.WriteFile("both", "# Rules\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var staging = StagingService.StageAsync(Writer, context, ["both"], Token);

        if (isLink)
        {
            (await Should.ThrowAsync<StagedOtherwiseException>(() => staging)).LeftOut.BrokenLinks.ShouldBe(["both"]);
            return;
        }

        await staging;
        _repository.Git("ls-files", "--stage", "both").ShouldStartWith("100644 ");
    }

    [Fact]
    public async Task StageAsync_StagesThatAFileOfSeveralNamesIsDeleted()
    {
        SkipUnlessLetterCaseIsIgnored();
        AddToIndex("A.txt", "upper\n");
        _repository.Git("commit", "--quiet", "--message", "Names that differ in letter case");
        _repository.DeleteFile("a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StagingService.StageAsync(Writer, context, ["a.txt", "A.txt"], Token);

        Status().ShouldBe(["D  A.txt", "D  a.txt"]);
    }

    [Fact]
    public async Task StageAsync_StagesFilesThatTheDiskTellsApart()
    {
        Assert.SkipWhen(IsLetterCaseIgnored(), "The file system takes them for one file.");
        AddToIndex("A.txt", "upper\n");
        _repository.WriteFile("A.txt", "changed\n").WriteFile("a.txt", "changed too\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StagingService.StageAsync(Writer, context, ["a.txt", "A.txt"], Token);

        _repository.Git("show", ":A.txt").ShouldBe("changed");
        _repository.Git("show", ":a.txt").ShouldBe("changed too");
    }

    [Fact]
    public async Task StageAsync_NeedsAPath()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<ArgumentException>(() => StagingService.StageAsync(Writer, context, [], Token));
    }

    private bool IsLetterCaseIgnored() => Path.Exists(_repository.FullPath(".GIT"));

    private void SkipUnlessLetterCaseIsIgnored() => Assert.SkipUnless(IsLetterCaseIgnored(), "The file system tells upper and lower case apart.");

    /// <summary>What a clone has in a working tree without links.</summary>
    private void CommitLinkAsFile(string name, string target)
    {
        _repository.Git("config", "core.symlinks", "false");
        AddToIndex(name, target, "120000");
        _repository.Git("commit", "--quiet", "--message", "Link");
        _repository.WriteFile(name, target);
    }

    private void AddToIndex(string name, string content, string mode = "100644")
    {
        _repository.WriteFile("content", content);
        var blob = _repository.Git("hash-object", "-w", "content");
        _repository.DeleteFile("content");
        _repository.Git("-c", "core.ignoreCase=false", "update-index", "--add", "--cacheinfo", $"{mode},{blob},{name}");
    }

    private string Index(params string[] patterns) => _repository.Git(["ls-files", "--stage", "--", .. patterns]);

    private void CreateRepositoryInside(string path)
    {
        _repository.Git("init", "--quiet", path);
        _repository.Git("-C", path, "config", "user.name", "Alice Example");
        _repository.Git("-C", path, "config", "user.email", "alice@example.com");
        _repository.Git("-C", path, "commit", "--quiet", "--allow-empty", "--message", "Inside");
    }

    private void WriteHook(string name)
    {
        var path = Path.Combine(_repository.GitDirectory, "hooks", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "#!/bin/sh\nexit 0\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private string[] Status() =>
        _repository.Git("status", "--porcelain", "--untracked-files=all").Split('\n', StringSplitOptions.RemoveEmptyEntries);
}
