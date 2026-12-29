using Burl.Core.Repair;
using Burl.Core.Repositories;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.Repair;

/// <summary>git does not take a folder for a repository when its HEAD is empty, so the file is written without git.</summary>
public sealed class HeadRepairTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly TestRepairs _repairs = new();
    private readonly DirectoryInfo _outside = Directory.CreateTempSubdirectory("burl-repair-");

    public HeadRepairTests()
    {
        _repository.WriteFile("a.txt", "a\n").Commit("First");
        _repository.Git("branch", "feature/one");
        _repository.Git("branch", "other");
    }

    public void Dispose()
    {
        TestDirectory.Delete(_outside.FullName);
        _repairs.Dispose();
        _repository.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Head => Path.Combine(_repository.GitDirectory, "HEAD");

    private Task<HeadChoices> ReadChoicesAsync() => ReadChoicesAsync(_repository.Path);

    private static async Task<HeadChoices> ReadChoicesAsync(string path) =>
        (await Should.ThrowAsync<HeadDamagedException>(() => Infrastructure.Repositories.OpenAsync(path))).Choices;

    private Task<string> RepairAsync(HeadChoices choices) => _repairs.Head.RepairAsync(_repository.Path, choices.Branch, choices.Commit, Token);

    [Theory]
    [InlineData(ObjectDamage.Empty)]
    [InlineData(ObjectDamage.Zeros)]
    [InlineData(ObjectDamage.Deleted)]
    public async Task Repair_GoesBackToTheLastBranch(ObjectDamage damage)
    {
        _repository.Git("switch", "--quiet", "feature/one");
        var (head, state) = (await File.ReadAllBytesAsync(Head, Token), _repository.Git("status", "--porcelain=v2", "--branch"));
        TestRepository.DamageFile(Head, damage);

        var choices = await ReadChoicesAsync();
        await RepairAsync(choices);

        if (_repository.HasRefFiles)
        {
            (choices.Branch, choices.Commit).ShouldBe(("feature/one", null));
            choices.Branches.ShouldBe(["feature/one", "main", "other"]);
        }

        (await File.ReadAllBytesAsync(Head, Token)).ShouldBe(head);
        _repository.Git("status", "--porcelain=v2", "--branch").ShouldBe(state);
        File.Exists(Head + ".lock").ShouldBeFalse();
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
    }

    [Fact]
    public async Task Repair_TakesTheBranchThatTheUserChooses()
    {
        Assert.SkipUnless(_repository.HasRefFiles, "There is nothing to choose.");
        _repository.Git("pack-refs", "--all");
        Directory.Delete(Path.Combine(_repository.GitDirectory, "logs"), recursive: true);
        TestRepository.DamageFile(Head, ObjectDamage.Empty);

        var choices = await ReadChoicesAsync();
        choices.Branch.ShouldBeNull();
        choices.Branches.ShouldBe(["feature/one", "main", "other"]);
        await Should.ThrowAsync<RepairOutdatedException>(() => _repairs.Head.RepairAsync(_repository.Path, "unknown", null, Token));
        await Should.ThrowAsync<RepairOutdatedException>(() => _repairs.Head.RepairAsync(_repository.Path, null, null, Token));
        await Should.ThrowAsync<ArgumentException>(() => _repairs.Head.RepairAsync(_repository.Path, "main\nother", null, Token));
        new FileInfo(Head).Length.ShouldBe(0);

        await _repairs.Head.RepairAsync(_repository.FullPath("."), "other", null, Token);

        _repository.Git("branch", "--show-current").ShouldBe("other");
    }

    [Fact]
    public async Task Undo_LetsTheUserChooseAgain()
    {
        TestRepository.DamageFile(Head, ObjectDamage.Zeros);
        var damaged = await File.ReadAllBytesAsync(Head, Token);
        var id = await RepairAsync(await ReadChoicesAsync());
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await _repairs.Service.UndoAsync(context, id, Token);

        (await File.ReadAllBytesAsync(Head, Token)).ShouldBe(damaged);
    }

    [Fact]
    public async Task Undo_WorksAlsoWhenTheFolderWasOpenedThroughALink()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows lets not everyone create links.");
        var link = Path.Combine(_outside.FullName, "link");
        Directory.CreateSymbolicLink(link, _repository.Path);
        TestRepository.DamageFile(Head, ObjectDamage.Empty);
        var id = await _repairs.Head.RepairAsync(link, "main", null, Token);
        await using var context = await Infrastructure.Repositories.OpenAsync(link);

        await _repairs.Service.UndoAsync(context, id, Token);

        new FileInfo(Head).Length.ShouldBe(0);
    }

    [Fact]
    public async Task Undo_LeavesAHeadThatChangedSince()
    {
        Assert.SkipUnless(_repository.HasRefFiles, "The file never changes.");
        TestRepository.DamageFile(Head, ObjectDamage.Empty);
        var id = await RepairAsync(await ReadChoicesAsync());
        _repository.Git("switch", "--quiet", "other");
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);

        await Should.ThrowAsync<RepairUndoConflictException>(() => _repairs.Service.UndoAsync(context, id, Token));

        _repository.Git("branch", "--show-current").ShouldBe("other");
    }

    [Fact]
    public async Task Choices_KnowABranchThatWasNeverLeft()
    {
        Assert.SkipUnless(_repository.HasRefFiles, "There is nothing to choose.");
        TestRepository.DamageFile(Head, ObjectDamage.Empty);

        (await ReadChoicesAsync()).Branch.ShouldBe("main");
    }

    [Theory]
    [InlineData("switch", "--quiet", "--orphan", "new")]
    [InlineData("symbolic-ref", "HEAD", "refs/heads/new")]
    public async Task Choices_KnowABranchThatGitDidNotNoteAsCheckedOut(params string[] command)
    {
        Assert.SkipUnless(_repository.HasRefFiles, "There is nothing to choose.");
        _repository.Git("switch", "--quiet", "other");
        _repository.Git(command);
        _repository.WriteFile("new.txt", "new\n").Commit("New");
        TestRepository.DamageFile(Head, ObjectDamage.Empty);

        (await ReadChoicesAsync()).Branch.ShouldBe("new");
    }

    /// <summary>A stash notes in the reflog of HEAD that it was reset, although no branch moved.</summary>
    [Fact]
    public async Task Choices_KnowTheBranchOfAStash()
    {
        Assert.SkipUnless(_repository.HasRefFiles, "There is nothing to choose.");
        _repository.Git("switch", "--quiet", "other");
        _repository.Git("switch", "--quiet", "--orphan", "new");
        _repository.WriteFile("new.txt", "new\n").Commit("New");
        _repository.WriteFile("new.txt", "changed\n").Git("stash", "--quiet");
        TestRepository.DamageFile(Head, ObjectDamage.Empty);

        (await ReadChoicesAsync()).Branch.ShouldBe("new");
    }

    [Theory]
    [InlineData(".git")]
    [InlineData(".git/refs")]
    public async Task Repair_NamesTheFolderOfTheRepositoryAlsoForItsGitDirectory(string folder)
    {
        TestRepository.DamageFile(Head, ObjectDamage.Empty);

        var failure = await Should.ThrowAsync<HeadDamagedException>(() => Infrastructure.Repositories.OpenAsync(_repository.FullPath(folder)));

        RepositoryPath.WithoutLinks(failure.RepositoryPath).ShouldBe(RepositoryPath.WithoutLinks(_repository.Path));
    }

    [Fact]
    public async Task Repair_WorksInABareRepository()
    {
        Assert.SkipUnless(_repository.HasRefFiles, "There is nothing to choose.");
        var path = Path.Combine(_outside.FullName, "bare.git");
        GitCli.Expect(_repository.Path, null, ["clone", "--quiet", "--bare", _repository.Path, path]);
        var file = Path.Combine(path, "HEAD");
        TestRepository.DamageFile(file, ObjectDamage.Zeros);

        (await ReadChoicesAsync(path)).Branches.ShouldBe(["feature/one", "main", "other"]);
        await _repairs.Head.RepairAsync(path, "other", null, Token);

        (await File.ReadAllTextAsync(file, Token)).ShouldBe("ref: refs/heads/other\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(path);
        context.IsBare.ShouldBeTrue();
    }

    [Fact]
    public async Task Choices_KnowABranchThatWasRenamed()
    {
        Assert.SkipUnless(_repository.HasRefFiles, "There is nothing to choose.");
        _repository.Git("switch", "--quiet", "other");
        _repository.Git("branch", "--move", "renamed");
        TestRepository.DamageFile(Head, ObjectDamage.Empty);

        (await ReadChoicesAsync()).Branch.ShouldBe("renamed");
    }

    [Theory]
    [InlineData("merge")]
    [InlineData("apply")]
    public async Task Repair_NamesNoBranchInTheMiddleOfARebase(string backend)
    {
        Assert.SkipUnless(_repository.HasRefFiles, "There is nothing to choose.");
        _repository.WriteFile("a.txt", "main\n").Commit("Main");
        _repository.Git("switch", "--quiet", "other");
        _repository.WriteFile("a.txt", "other\n").Commit("Other");
        _repository.TryGit("rebase", $"--{backend}", "main").ExitCode.ShouldNotBe(0);
        var (head, state) = (await File.ReadAllBytesAsync(Head, Token), _repository.Git("status"));
        TestRepository.DamageFile(Head, ObjectDamage.Empty);

        var choices = await ReadChoicesAsync();
        await RepairAsync(choices);

        choices.Branch.ShouldBeNull();
        (await File.ReadAllBytesAsync(Head, Token)).ShouldBe(head);
        _repository.Git("status").ShouldBe(state);
        _repository.Git("rebase", "--abort");
        _repository.Git("branch", "--show-current").ShouldBe("other");
    }

    [Fact]
    public async Task Repair_StaysOnTheBranchWhileMailIsApplied()
    {
        Assert.SkipUnless(_repository.HasRefFiles, "There is nothing to choose.");
        _repository.WriteFile("a.txt", "main\n").Commit("Main");
        var patch = _repository.Git("format-patch", "-1", "--output-directory", _outside.FullName);
        _repository.Git("switch", "--quiet", "other");
        _repository.WriteFile("a.txt", "other\n").Commit("Other");
        _repository.TryGit("am", "--quiet", patch).ExitCode.ShouldNotBe(0);
        TestRepository.DamageFile(Head, ObjectDamage.Empty);

        (await ReadChoicesAsync()).Branch.ShouldBe("other");
    }

    [Theory]
    [InlineData("switch", "--quiet", "--detach")]
    [InlineData("checkout", "--quiet", "v1")]
    public async Task Repair_GoesBackToACommitWithoutABranch(params string[] command)
    {
        Assert.SkipUnless(_repository.HasRefFiles, "There is nothing to choose.");
        _repository.Git("tag", "v1");
        _repository.Git(command);
        var commit = _repository.Git("rev-parse", "HEAD");
        TestRepository.DamageFile(Head, ObjectDamage.Empty);

        var choices = await ReadChoicesAsync();
        await Should.ThrowAsync<RepairOutdatedException>(() => _repairs.Head.RepairAsync(_repository.Path, null, new string('a', commit.Length), Token));
        await RepairAsync(choices);

        (choices.Branch, choices.Commit).ShouldBe((null, commit));
        (await File.ReadAllTextAsync(Head, Token)).ShouldBe(commit + "\n");
    }

    [Fact]
    public async Task Repair_OfAWorktreeOffersNoBranchOfAnotherOne()
    {
        Assert.SkipUnless(_repository.HasRefFiles, "There is nothing to choose.");
        var path = Path.Combine(_outside.FullName, "worktree");
        _repository.Git("worktree", "add", "--quiet", path, "other");
        var head = Path.Combine(_repository.GitDirectory, "worktrees", "worktree", "HEAD");
        TestRepository.DamageFile(head, ObjectDamage.Empty);

        var choices = await ReadChoicesAsync(path);
        await Should.ThrowAsync<RepairOutdatedException>(() => _repairs.Head.RepairAsync(path, "main", null, Token));
        await _repairs.Head.RepairAsync(path, "other", null, Token);

        choices.Branches.ShouldBe(["feature/one", "other"]);
        GitCli.Expect(path, null, ["branch", "--show-current"]).ShouldBe("other");
        _repository.Git("branch", "--show-current").ShouldBe("main");
    }

    [Fact]
    public async Task Repair_TakesAnyNameBeforeTheFirstCommit()
    {
        using var repository = TestRepository.Create();
        Assert.SkipUnless(repository.HasRefFiles, "There is nothing to choose.");
        TestRepository.DamageFile(Path.Combine(repository.GitDirectory, "HEAD"), ObjectDamage.Empty);

        (await ReadChoicesAsync(repository.Path)).Branches.ShouldBeEmpty();
        await _repairs.Head.RepairAsync(repository.Path, "trunk", null, Token);

        repository.Git("branch", "--show-current").ShouldBe("trunk");
    }

    [Fact]
    public async Task Repair_LeavesAHeadThatIsNotDamaged()
    {
        var head = await File.ReadAllBytesAsync(Head, Token);

        await Should.ThrowAsync<RepairOutdatedException>(() => _repairs.Head.RepairAsync(_repository.Path, "other", null, Token));

        (await File.ReadAllBytesAsync(Head, Token)).ShouldBe(head);
        _repairs.Count.ShouldBe(0);
    }

    /// <summary>A power failure makes no folder of a file, and nobody ever writes to a pipe.</summary>
    [Fact]
    public async Task Repair_ReplacesAPipeButNoFolder()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no pipes in a folder.");
        Assert.SkipUnless(_repository.HasRefFiles, "There is nothing to choose.");
        await Pipe.CreateAsync(Head, Token);

        await Task.Run(() => _repairs.Head.RepairAsync(_repository.Path, "main", null, Token), Token).WaitAsync(TimeSpan.FromSeconds(30), Token);

        _repository.Git("branch", "--show-current").ShouldBe("main");
        File.Delete(Head);
        Directory.CreateDirectory(Head);
        await Should.ThrowAsync<RepairOutdatedException>(() => _repairs.Head.RepairAsync(_repository.Path, "main", null, Token));
        (await Should.ThrowAsync<NotARepositoryException>(() => Infrastructure.Repositories.OpenAsync(_repository.Path))).ShouldNotBeOfType<HeadDamagedException>();
    }

    [Fact]
    public async Task Repair_WaitsForNoOtherProgram()
    {
        TestRepository.DamageFile(Head, ObjectDamage.Empty);
        await File.WriteAllTextAsync(Head + ".lock", string.Empty, Token);

        await Should.ThrowAsync<RepositoryLockedException>(() => _repairs.Head.RepairAsync(_repository.Path, "main", null, Token));

        new FileInfo(Head).Length.ShouldBe(0);
        File.Exists(Head + ".lock").ShouldBeTrue();
    }
}
