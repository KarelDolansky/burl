using System.Diagnostics;
using Burl.Core.Staging;
using Burl.Core.Stashes;
using Burl.Core.Storage;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Burl.Core.Tests.Writing;

/// <summary>They need a file system that does not tell upper and lower case apart.</summary>
public sealed class RenamedInCaseTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly DirectoryInfo _state = Directory.CreateTempSubdirectory("burl-discarded-");

    public RenamedInCaseTests()
    {
        _repository.WriteFile("École.md", "text\n").WriteFile("Read.md", "read\n").WriteFile("Été/a.txt", "a\n").WriteFile("other.txt", "other\n");
        _repository.Commit("Initial");
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        _repository.Git("config", "core.quotePath", "false");
    }

    public void Dispose()
    {
        _state.Delete(recursive: true);
        _repository.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RepositoryWriter Writer => Writers.Create();

    private DiscardBackupStore Backups =>
        new(Options.Create(new DiscardBackupOptions { Directory = _state.FullName }), TimeProvider.System, NullLogger<DiscardBackupStore>.Instance);

    [Theory]
    [InlineData("École.md", "école.md", true)]
    [InlineData("Read.md", "READ.md", false)]
    public async Task StageAsync_LeavesOutTheNewName(string tracked, string name, bool ignoreCase)
    {
        Rename(tracked, name, ignoreCase);
        _repository.WriteFile(name, "mine\n").WriteFile("other.txt", "changed\n").WriteFile("ñew.txt", "new\n");
        Status().ShouldBe([$" M {tracked}", " M other.txt", $"?? {name}", "?? ñew.txt"], ignoreOrder: true);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var failure = await Should.ThrowAsync<StagedOtherwiseException>(() => StagingService.StageAsync(Writer, context, [name, "other.txt", "ñew.txt"], Token));

        failure.LeftOut.Paths.ShouldBe([name]);
        failure.LeftOut.Renamed.First.ShouldBe(new RenamedInCaseFile(name, tracked));
        failure.Message.ShouldStartWith($"'{name}' is not staged. This disk does not tell upper and lower case apart, so '{name}' is the file that the repository has as '{tracked}'");
        failure.Message.ShouldContain($"'git rm --cached \"{tracked}\"'");
        Status().ShouldBe([$" M {tracked}", "M  other.txt", $"?? {name}", "A  ñew.txt"], ignoreOrder: true);

        await StagingService.StageAsync(Writer, context, [tracked], Token);
        _repository.Git("show", $":{tracked}").ShouldBe("mine");

        _repository.Git("rm", "--quiet", "--cached", "--force", tracked);
        await StagingService.StageAsync(Writer, context, [name], Token);
        IndexNames().ShouldContain(name);
        IndexNames().ShouldNotContain(tracked);
    }

    [Theory]
    [InlineData("été")]
    [InlineData("été/")]
    [InlineData("été/a.txt")]
    public async Task StageAsync_LeavesOutARenamedFolder(string path)
    {
        Rename("Été", "été");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = IndexNames();

        var renamed = (await Should.ThrowAsync<StagedOtherwiseException>(() => StagingService.StageAsync(Writer, context, [path], Token))).LeftOut.Renamed;

        renamed.Paths.ShouldBe([path.TrimEnd('/')]);
        renamed.First.ShouldBe(new RenamedInCaseFile("été/a.txt", "Été/a.txt"));
        IndexNames().ShouldBe(before);
    }

    [Fact]
    public async Task StageAsync_LeavesOutARenamedRepositoryInTheFolder()
    {
        _repository.Git("init", "--quiet", "Über");
        _repository.Git("-C", "Über", "-c", "user.name=Alice Example", "-c", "user.email=alice@example.com", "commit", "--quiet", "--allow-empty", "--message", "Inside");
        _repository.Git("add", "Über");
        _repository.Git("commit", "--quiet", "--message", "Repository inside");
        Rename("Über", "über");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var before = IndexNames();

        (await Should.ThrowAsync<StagedOtherwiseException>(() => StagingService.StageAsync(Writer, context, ["über"], Token)))
            .LeftOut.Paths.ShouldBe(["über"]);

        IndexNames().ShouldBe(before);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StageAsync_StagesFilesOfAFolderThatTellsThemApart(bool isRename)
    {
        SkipUnlessLetterCaseIsIgnored();
        Directory.CreateDirectory(_repository.FullPath("apart"));
        TellLetterCaseApart(_repository.FullPath("apart"));
        _repository.WriteFile("apart/É.txt", "upper\n");
        _repository.Commit("Folder that tells letter case apart");
        _repository.WriteFile("apart/é.txt", "lower\n");
        if (isRename)
        {
            _repository.DeleteFile("apart/É.txt");
        }

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StagingService.StageAsync(Writer, context, ["apart/é.txt"], Token);

        Status().ShouldBe(isRename ? [" D apart/É.txt", "A  apart/é.txt"] : ["A  apart/é.txt"]);
    }

    [Fact]
    public async Task StageAsync_FindsAFileRenamedSinceTheLastTime()
    {
        SkipUnlessLetterCaseIsIgnored();
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        _repository.WriteFile("other.txt", "changed\n");
        await StagingService.StageAsync(Writer, context, ["other.txt"], Token);
        Rename("École.md", "école.md");
        var before = IndexNames();

        await Should.ThrowAsync<StagedOtherwiseException>(() => StagingService.StageAsync(Writer, context, ["école.md"], Token));

        IndexNames().ShouldBe(before);
    }

    [Fact]
    public async Task StageAsync_StagesTheTrackedNameOfARenameThatGitKnows()
    {
        Rename("Read.md", "READ.md");
        _repository.WriteFile("READ.md", "mine\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await StagingService.StageAsync(Writer, context, ["Read.md"], Token);

        Status().ShouldBe(["M  Read.md"]);
    }

    [Fact]
    public async Task DiscardAsync_DeletesNoTrackedFileUnderItsNewName()
    {
        Rename("École.md", "école.md");
        _repository.WriteFile("école.md", "mine\n").WriteFile("new.txt", "new\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<ArgumentException>(() => DiscardService.DiscardAsync(Writer, Backups, context, ["new.txt", "école.md"], withoutBackup: false, Token)))
            .Message.ShouldStartWith("'école.md' is the file that the repository has as 'École.md'");

        File.ReadAllText(_repository.FullPath("école.md")).ShouldBe("mine\n");
        File.Exists(_repository.FullPath("new.txt")).ShouldBeTrue();
    }

    [Fact]
    public async Task DiscardAsync_SetsAFileThatIsChosenUnderBothNamesBackOnce()
    {
        Rename("École.md", "école.md");
        _repository.WriteFile("école.md", "mine\n").WriteFile("new.txt", "new\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        var backups = Backups;

        var result = await DiscardService.DiscardAsync(Writer, backups, context, ["École.md", "new.txt", "école.md"], withoutBackup: false, Token);

        result.Paths.ShouldBe(["École.md", "new.txt"]);
        File.ReadAllText(_repository.FullPath("École.md")).ShouldBe("text\n");
        Status().ShouldBeEmpty();
        await DiscardService.UndoAsync(Writer, backups, context, result.BackupId!, Token);
        File.ReadAllText(_repository.FullPath("École.md")).ShouldBe("mine\n");
        Status().ShouldBe([" M École.md", "?? new.txt"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PushAsync_MakesNoStashThatCannotComeBack(bool chosen)
    {
        Rename("École.md", "école.md");
        _repository.WriteFile("école.md", "mine\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        (await Should.ThrowAsync<PathNotStashableException>(() => chosen
                ? StashWriteService.PushPathsAsync(Writer, context, message: null, ["École.md", "école.md"], evenIfFiltered: false, Token)
                : StashWriteService.PushAsync(Writer, context, message: null, includeUntracked: true, evenIfFiltered: false, Token)))
            .Message.ShouldStartWith("Cannot stash école.md: it is the file that the repository has as 'École.md'");

        _repository.Git("stash", "list").ShouldBeEmpty();
        File.ReadAllText(_repository.FullPath("école.md")).ShouldBe("mine\n");

        (await (chosen
            ? StashWriteService.PushPathsAsync(Writer, context, message: null, ["École.md"], evenIfFiltered: false, Token)
            : StashWriteService.PushAsync(Writer, context, message: null, includeUntracked: false, evenIfFiltered: false, Token))).ShouldBeTrue();
        File.ReadAllText(_repository.FullPath("École.md")).ShouldBe("text\n");
        await StashWriteService.ApplyAsync(Writer, context, _repository.Git("rev-parse", "stash@{0}"), pop: true, restoreIndex: false, Token);
        File.ReadAllText(_repository.FullPath("École.md")).ShouldBe("mine\n");
    }

    /// <summary>In two steps, because a file system can take the change of letter case alone for none.</summary>
    private void Rename(string from, string to, bool ignoreCase = true)
    {
        SkipUnlessLetterCaseIsIgnored();
        _repository.Git("config", "core.ignoreCase", ignoreCase ? "true" : "false");
        Directory.Move(_repository.FullPath(from), _repository.FullPath("moved"));
        Directory.Move(_repository.FullPath("moved"), _repository.FullPath(to));
    }

    /// <summary>As WSL does with its folders on a disk of Windows.</summary>
    private static void TellLetterCaseApart(string directory)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Only an administrator can set that.");
        using var chattr = Process.Start("chattr", ["-F", directory]);
        chattr.WaitForExit();
        chattr.ExitCode.ShouldBe(0);
    }

    private void SkipUnlessLetterCaseIsIgnored() =>
        Assert.SkipUnless(Path.Exists(_repository.FullPath(".GIT")), "The file system tells upper and lower case apart.");

    private string[] IndexNames() => _repository.Git("ls-files").Split('\n');

    private string[] Status() =>
        _repository.Git("status", "--porcelain", "--untracked-files=all").Split('\n', StringSplitOptions.RemoveEmptyEntries);
}
