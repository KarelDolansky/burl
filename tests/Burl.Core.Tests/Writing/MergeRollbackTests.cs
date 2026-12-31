using System.Text.RegularExpressions;
using Burl.Core.Git;
using Burl.Core.Operations;
using Burl.Core.Repositories;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.Writing;

/// <summary>git gives up a merge, resets the files and brings back the local changes, or does not.</summary>
public sealed class MergeRollbackTests : IDisposable
{
    private const string Mine = "my change\n";
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);
    private readonly TestRepository _repository = TestRepository.Create();

    public MergeRollbackTests()
    {
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        _repository
            .WriteFile("a.txt", "a\n")
            .WriteFile("held/merged.txt", "base\n")
            .WriteFile("held/notes.txt", "base\n")
            .WriteFile("notes.txt", "base\n")
            .Commit("First");
        _repository.Git("switch", "--quiet", "--create", "topic");
        _repository.WriteFile("a.txt", "topic\n").WriteFile("held/merged.txt", "topic\n").Commit("Topic");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("main.txt", "main\n").Commit("Main");
    }

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Read(string path) => File.ReadAllText(_repository.FullPath(path));

    private string Stashes() => _repository.Git("stash", "list", "--format=%H %gs");

    [Fact]
    public async Task ChangesThatGitDoesNotBringBack_GoToTheListOfStashes()
    {
        Assert.SkipWhen(InstalledGit.Version < new GitVersion(2, 38, 0), "Older git does not reset the files.");
        _repository.WriteFile("notes.txt", Mine).WriteFile("held/notes.txt", Mine);
        using var held = HoldFolderOnceGitWrites();

        var failure = await Should.ThrowAsync<ChangesPutAsideException>(MergeAsync);

        failure.Output.ShouldContain("held/merged.txt");
        failure.Place.ShouldBe(StashPlace.List);
        Read("notes.txt").ShouldBe("base\n");
        Stashes().ShouldBe($"{failure.Commit} autostash");
        _repository.Git("show", "stash@{0}:notes.txt").ShouldBe(Mine.TrimEnd());
        _repository.Git("show", "stash@{0}:held/notes.txt").ShouldBe(Mine.TrimEnd());
        _repository.Git("log", "-1", "--format=%s").ShouldBe("Main");
    }

    [Fact]
    public async Task ChangesThatGitBringsBack_StayWhereTheyAre()
    {
        _repository.WriteFile("notes.txt", Mine);
        using var held = HoldFolderOnceGitWrites();

        var failure = await Should.ThrowAsync<FilesNotWrittenException>(MergeAsync);

        failure.Output.ShouldContain("held/merged.txt");
        Read("notes.txt").ShouldBe(Mine);
        Stashes().ShouldBeEmpty();
    }

    [Fact]
    public async Task ChangesThatGitDoesNotSee_ArePutBack()
    {
        _repository.Git("update-index", "--assume-unchanged", "notes.txt");
        _repository.WriteFile("notes.txt", Mine);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(_repository.FullPath("notes.txt"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        using var held = HoldFolderOnceGitWrites();

        var failure = await Should.ThrowAsync<FilesNotWrittenException>(MergeAsync);

        failure.Output.ShouldContain("held/merged.txt");
        Read("notes.txt").ShouldBe(Mine);
        _repository.Git("ls-files", "-v", "notes.txt").ShouldBe("h notes.txt");
        Directory.GetFiles(_repository.Path).Select(Path.GetFileName).Order().ShouldBe(["a.txt", "main.txt", "notes.txt"]);
        if (!OperatingSystem.IsWindows())
        {
            File.GetUnixFileMode(_repository.FullPath("notes.txt")).ShouldBe(UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangesThatGitDoesNotSee_AreNamedWhenTheyCannotBePutBack(bool isStashedToo)
    {
        Assert.SkipWhen(InstalledGit.Version < new GitVersion(2, 38, 0), "Older git does not reset the files.");
        _repository.Git("update-index", "--assume-unchanged", "notes.txt");
        _repository.WriteFile("notes.txt", Mine);
        if (isStashedToo)
        {
            _repository.WriteFile("main.txt", Mine).WriteFile("held/notes.txt", Mine);
        }

        using var held = HoldFolderOnceGitWrites();
        using var runner = new ObservedGitRunner(Runners.Create()) { FailsStreaming = request => request.Arguments is ["cat-file", "blob", _] };
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path, runner);

        var failure = await Should.ThrowAsync<MarkedFilesResetException>(() =>
            OperationService.MergeAsync(Writers.CreateTrusting(), context, "main", "refs/heads/topic", Timeout, Token));

        Read("notes.txt").ShouldBe("base\n");
        var copy = Regex.Match(failure.Message, "'notes.txt'.*'git cat-file blob ([0-9a-f]+)'").Groups[1].Value;
        _repository.Git("cat-file", "blob", copy).ShouldBe(Mine.TrimEnd());
        failure.InnerException.ShouldBeOfType(isStashedToo ? typeof(ChangesPutAsideException) : typeof(FilesNotWrittenException));
        failure.Message.ShouldEndWith(failure.InnerException!.Message);
    }

    [Fact]
    public async Task AMergeIsNotStarted_WhenChangesThatGitDoesNotSeeCannotBeCopied()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("The rights of a folder do not stop its owner there.");
            return;
        }

        HeldFile.SkipForRoot();
        Assert.SkipWhen(InstalledGit.Version < new GitVersion(2, 38, 0), "Older git does not reset the files.");
        _repository.Git("update-index", "--assume-unchanged", "notes.txt");
        _repository.WriteFile("notes.txt", Mine);
        var objects = _repository.FullPath(".git/objects");
        var folders = Directory.GetDirectories(objects).Append(objects).ToList();
        foreach (var folder in folders)
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        try
        {
            (await Should.ThrowAsync<MarkedFilesChangedException>(MergeAsync)).Paths.ShouldBe(["notes.txt"]);
        }
        finally
        {
            foreach (var folder in folders)
            {
                File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        Read("notes.txt").ShouldBe(Mine);
        _repository.Git("log", "-1", "--format=%s").ShouldBe("Main");
    }

    [Theory]
    [InlineData("topic", null)]
    [InlineData("conflict", OperationInProgress.Merge)]
    public async Task AMergeThatIsNotGivenUp_MakesNoStash(string branch, OperationInProgress? stoppedIn)
    {
        _repository.Git("branch", "conflict", "topic");
        if (stoppedIn is not null)
        {
            _repository.WriteFile("a.txt", "main\n").Commit("Conflict");
        }

        _repository.WriteFile("notes.txt", Mine);
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        var outcome = await OperationService.MergeAsync(Writers.Create(), context, "main", "refs/heads/" + branch, Timeout, Token);

        outcome.StoppedIn.ShouldBe(stoppedIn);
        Read("notes.txt").ShouldBe(Mine);
        Stashes().ShouldBeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMergeWhoseCommitCannotBeSigned_MakesNoSecondStash(bool stashesByItself)
    {
        _repository.Git("config", "commit.gpgSign", "true");
        _repository.Git("config", "gpg.program", "no-such-program");
        _repository.WriteFile("notes.txt", Mine);
        if (stashesByItself)
        {
            _repository.Git("config", "branch.main.mergeOptions", "--autostash");
        }

        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<OperationStoppedException>(() =>
            OperationService.MergeAsync(Writers.CreateTrusting(), context, "main", "refs/heads/topic", Timeout, Token));

        Read("notes.txt").ShouldBe(stashesByItself ? "base\n" : Mine);
        _repository.TryGit("rev-parse", "--verify", "--quiet", "MERGE_AUTOSTASH").ExitCode.ShouldBe(stashesByItself ? 0 : 1);
        Stashes().ShouldBeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangesAreNotedOnlyBeforeAMergeThatCouldLoseThem(bool hasChanges)
    {
        if (hasChanges)
        {
            _repository.WriteFile("notes.txt", Mine);
        }

        using var runner = new ObservedGitRunner(Runners.Create());
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await OperationService.MergeAsync(Writers.CreateTrusting(runner: runner), context, "main", "refs/heads/topic", Timeout, Token);

        runner.Requests.Exists(request => request.Arguments is ["stash", "create"])
            .ShouldBe(hasChanges && InstalledGit.Version >= new GitVersion(2, 38, 0));
    }

    /// <summary>The folder <c>held</c> cannot be changed any more once git has written the first file of the merge.</summary>
    private IDisposable HoldFolderOnceGitWrites() => HeldFile.HoldOnceGitWrites(_repository, "a.txt", "held/merged.txt");

    private async Task MergeAsync()
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        await OperationService.MergeAsync(Writers.CreateTrusting(), context, "main", "refs/heads/topic", Timeout, Token);
    }
}
