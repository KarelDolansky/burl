using Burl.Core.Branches;
using Burl.Core.Committing;
using Burl.Core.Remotes;
using Burl.Core.Repositories;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.Branches;

/// <summary>Branches and tags whose names differ only in letter case, on a disk that does not tell it apart.</summary>
public sealed class SharedRefFilesTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly string _first;
    private readonly string _work;

    /// <summary>The branch <c>topic</c> has a commit that is nowhere else, and git keeps all refs in one file.</summary>
    public SharedRefFilesTests()
    {
        _first = _repository.WriteFile("a.txt", "a\n").Commit("First");
        _repository.Git("switch", "--quiet", "--create", "topic");
        _work = _repository.WriteFile("work.txt", "work\n").Commit("Work");
        _repository.Git("switch", "--quiet", "main");
        _repository.Git("pack-refs", "--all");
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RepositoryWriter Writer => Writers.Create();

    private string Branches => _repository.Git("for-each-ref", "--format=%(refname:short) %(objectname)", "refs/heads");

    public void Dispose() => _repository.Dispose();

    private Task<RepositoryContext> OpenAsync()
    {
        Assert.SkipUnless(Path.Exists(_repository.FullPath(".GIT")), "The file system tells upper and lower case apart.");
        Assert.SkipWhen(Directory.Exists(_repository.FullPath(".git/reftable")), "The refs are in no files.");
        return Infrastructure.Repositories.OpenAsync(_repository.Path);
    }

    [Theory]
    [InlineData("Topic", "Choose another name")]
    [InlineData("TOPIC/one", "'TOPIC/one' and 'topic' cannot both exist")]
    public async Task ANewBranchIsRefusedWhenItWouldShareAFile(string name, string advice)
    {
        await using var context = await OpenAsync();
        var before = Branches;

        foreach (var switchTo in new[] { false, true })
        {
            var refused = await Should.ThrowAsync<RefNameCollidesException>(() => BranchService.CreateAsync(Writer, context, name, _first, switchTo, leftCommit: null, Token));

            refused.Existing.ShouldBe("topic");
            refused.Message.ShouldContain(advice);
        }

        Branches.ShouldBe(before);
        _repository.Git("symbolic-ref", "HEAD").ShouldBe("refs/heads/main");
    }

    [Fact]
    public async Task ANewBranchIsRefusedInTheFolderOfAnotherOne()
    {
        _repository.Git("branch", "Fix/one");
        await using var context = await OpenAsync();

        (await Should.ThrowAsync<RefNameCollidesException>(() => BranchService.CreateAsync(Writer, context, "fix/two", _first, switchTo: true, leftCommit: null, Token)))
            .Message.ShouldContain("Write the folder as in 'Fix/one'");
        (await Should.ThrowAsync<RefNameCollidesException>(() => BranchService.CreateAsync(Writer, context, "fix", _first, switchTo: true, leftCommit: null, Token)))
            .Message.ShouldContain("'fix' and 'Fix/one' cannot both exist");
        await BranchService.CreateAsync(Writer, context, "Fix/two", _first, switchTo: true, leftCommit: null, Token);

        _repository.Git("branch", "--show-current").ShouldBe("Fix/two");
        Branches.ShouldContain($"Fix/two {_first}");
    }

    [Fact]
    public async Task ANewBranchIsRefusedInAFolderThatWasLeftEmpty()
    {
        await using var context = await OpenAsync();
        Directory.CreateDirectory(_repository.FullPath(".git/refs/heads/Fix"));

        (await Should.ThrowAsync<RefNameCollidesException>(() => BranchService.CreateAsync(Writer, context, "fix/two", _first, switchTo: false, leftCommit: null, Token)))
            .Message.ShouldContain("Write the folder as in 'Fix'");
    }

    [Fact]
    public async Task ABranchIsRenamedOnlyToANameOfItsOwn()
    {
        _repository.Git("branch", "Fix/one");
        await using var context = await OpenAsync();

        await Should.ThrowAsync<RefNameCollidesException>(() => BranchService.RenameAsync(Writer, context, "Fix/one", "Topic", Token));
        await BranchService.RenameAsync(Writer, context, "Fix/one", "fix/one", Token);
        Branches.ShouldContain($"fix/one {_first}");

        _repository.Git("branch", "fix/two");
        await Should.ThrowAsync<RefNameCollidesException>(() => BranchService.RenameAsync(Writer, context, "fix/one", "FIX/one", Token));
        Branches.ShouldContain($"fix/one {_first}");
        Branches.ShouldContain($"fix/two {_first}");
    }

    [Fact]
    public async Task ABranchInTheFileOfAnotherOneIsLeftAlone()
    {
        await using var context = await OpenAsync();
        _repository.Git("branch", "Topic", _first);
        var before = Branches;

        Func<Task>[] writes =
        [
            () => BranchService.DeleteAsync(Writer, context, "topic", unmergedCommit: null, Token),
            () => BranchService.DeleteAsync(Writer, context, "topic", _first, Token),
            () => BranchService.RenameAsync(Writer, context, "topic", "other", Token),
            () => BranchService.SwitchAsync(Writer, context, "topic", leftCommit: null, Token),
            () => BranchService.CreateAsync(Writer, context, "other", "refs/heads/topic", switchTo: false, leftCommit: null, Token),
        ];
        foreach (var write in writes)
        {
            var refused = await Should.ThrowAsync<RefFileSharedException>(write);
            refused.Stored.ShouldBe("Topic");
            refused.Message.ShouldContain("git pack-refs --all");
        }

        Branches.ShouldBe(before);

        _repository.Git("pack-refs", "--all");
        await BranchService.RenameAsync(Writer, context, "Topic", "other", Token);
        await BranchService.SwitchAsync(Writer, context, "topic", leftCommit: null, Token);

        Branches.ShouldBe($"main {_first}\nother {_first}\ntopic {_work}");
        _repository.Git("rev-parse", "HEAD").ShouldBe(_work);
    }

    [Fact]
    public async Task TheBranchThatOwnsTheFileCanBeDeleted()
    {
        await using var context = await OpenAsync();
        _repository.Git("branch", "Topic", _first);

        await BranchService.DeleteAsync(Writer, context, "Topic", unmergedCommit: null, Token);

        Branches.ShouldBe($"main {_first}\ntopic {_work}");
    }

    [Fact]
    public async Task NothingIsCommittedOnTheCommitsOfAnotherBranch()
    {
        _repository.Git("switch", "--quiet", "topic");
        await using var context = await OpenAsync();
        _repository.Git("branch", "Topic", _first);
        _repository.WriteFile("more.txt", "more\n").Git("add", "--all");
        var before = Branches;

        await Should.ThrowAsync<RefFileSharedException>(() => CommitService.CommitAsync(Writer, context, "topic", seen: null, "More", amends: null, TimeSpan.FromMinutes(1), Token));

        Branches.ShouldBe(before);
        _repository.Git("pack-refs", "--all");
        _repository.Git("rev-parse", "HEAD").ShouldBe(_work);
    }

    [Fact]
    public async Task ACurrentBranchWithAnotherSpellingIsNotDeleted()
    {
        _repository.Git("branch", "Fix/one");
        await using var context = await OpenAsync();
        _repository.Git("switch", "--quiet", "--create", "fix/two");
        var commit = _repository.WriteFile("more.txt", "more\n").Commit("More");
        Branches.ShouldContain($"Fix/two {commit}");

        for (var isPacked = false; ; isPacked = true)
        {
            var refused = await Should.ThrowAsync<RefFileSharedException>(() => BranchService.DeleteAsync(Writer, context, "Fix/two", commit, Token));
            refused.Message.ShouldContain("Switch to 'Fix/two' first");
            await Should.ThrowAsync<RefFileSharedException>(() => BranchService.RenameAsync(Writer, context, "Fix/two", "other", Token));
            if (isPacked)
            {
                break;
            }

            _repository.Git("pack-refs", "--all");
        }

        Branches.ShouldContain($"Fix/two {commit}");
    }

    [Fact]
    public async Task ATagGetsAndLosesOnlyItsOwnFile()
    {
        _repository.Git("tag", "v1", _work);
        _repository.Git("pack-refs", "--all");
        await using var context = await OpenAsync();

        (await Should.ThrowAsync<RefNameCollidesException>(() => TagService.CreateAsync(Writer, context, "V1", _first, message: null, Token))).Existing.ShouldBe("v1");
        _repository.Git("tag", "--list").ShouldBe("v1");

        _repository.Git("tag", "V1", _first);
        await Should.ThrowAsync<RefFileSharedException>(() => TagService.DeleteAsync(Writer, context, "v1", _first, Token));
        await TagService.DeleteAsync(Writer, context, "V1", _first, Token);

        _repository.Git("for-each-ref", "--format=%(refname:short) %(objectname)", "refs/tags").ShouldBe($"v1 {_work}");
    }

    [Fact]
    public async Task ABranchThatHeadSpellsOtherwiseIsNeitherPulledNorPushed()
    {
        _repository.Git("branch", "Fix/one");
        await using var context = await OpenAsync();
        _repository.Git("switch", "--quiet", "--create", "fix/two");
        _repository.Git("remote", "add", "origin", _repository.Path);

        (await Should.ThrowAsync<RefFileSharedException>(() => RemoteService.PushAsync(Writers.CreateTrusting(), context, "fix/two", "origin", commit: null, forceWithLease: false, progress: null, TimeSpan.FromMinutes(1), Token)))
            .Message.ShouldContain("Switch to 'Fix/two' first");
        await BranchService.SwitchAsync(Writers.CreateTrusting(), context, "Fix/two", leftCommit: null, Token);

        _repository.Git("symbolic-ref", "HEAD").ShouldBe("refs/heads/Fix/two");
    }

    [Fact]
    public async Task ACurrentBranchThatGitHasUnderAnotherNameComesBackWithASwitch()
    {
        _repository.Git("branch", "Fix/one");
        await using var context = await OpenAsync();
        _repository.Git("switch", "--quiet", "--create", "fix/two");
        var commit = _repository.WriteFile("more.txt", "more\n").Commit("More");
        _repository.WriteFile("more.txt", "staged\n").Git("add", "--all");
        _repository.WriteFile("a.txt", "changed\n");
        _repository.Git("pack-refs", "--all");

        (await Should.ThrowAsync<HeadUnreadableException>(() => StatusService.GetStatusAsync(context, Token))).Message.ShouldContain("switch to 'Fix/two'");
        await Should.ThrowAsync<HeadUnreadableException>(() => CommitService.CommitAsync(Writer, context, "fix/two", seen: null, "New", amends: null, TimeSpan.FromMinutes(1), Token));
        await BranchService.SwitchAsync(Writer, context, "Fix/two", leftCommit: null, Token);

        _repository.Git("symbolic-ref", "HEAD").ShouldBe("refs/heads/Fix/two");
        _repository.Git("rev-parse", "HEAD").ShouldBe(commit);
        _repository.Git("status", "--porcelain").ShouldBe(" M a.txt\nM  more.txt");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFetchSaysWhichNamesOfTheRemoteCollide(bool isPull)
    {
        await using var context = await OpenAsync();
        using var other = CreateRemote();
        _repository.Git("remote", "add", "origin", other.Path);
        _repository.Git("fetch", "--quiet", "origin", "main:refs/remotes/origin/main");
        _repository.Git("branch", "--quiet", "--set-upstream-to=origin/main", "main");
        using var copy = _repository.Copy();
        Assert.SkipWhen(copy.TryGit("fetch", "origin").ExitCode == 0, "This version of git stores one of them without a word.");

        var refused = await Should.ThrowAsync<RemoteNamesCollideException>(() => isPull
            ? RemoteService.PullAsync(Writers.CreateTrusting(), context, "main", PullMode.Default, progress: null, TimeSpan.FromMinutes(1), Token)
            : RemoteService.FetchAsync(Writers.CreateTrusting(), context, "origin", progress: null, TimeSpan.FromMinutes(1), Token));

        refused.Names.ShouldBe(["Change", "change"], ignoreOrder: true);
        refused.Message.Contains("Nothing was merged", StringComparison.Ordinal).ShouldBe(isPull);
        _repository.Git("rev-parse", "HEAD").ShouldBe(_first);
    }

    /// <summary>A repository with the branches <c>change</c> and <c>Change</c>, which are apart in the file of all refs.</summary>
    private static TestRepository CreateRemote()
    {
        var remote = TestRepository.Create();
        remote.WriteFile("b.txt", "b\n").Commit("Theirs");
        foreach (var name in new[] { "change", "Change" })
        {
            remote.Git("switch", "--quiet", "--detach", "main");
            var commit = remote.WriteFile("b.txt", name + "\n").Commit(name);
            remote.Git("switch", "--quiet", "main");
            remote.Git("update-ref", "refs/heads/" + name, commit);
            remote.Git("pack-refs", "--all");
        }

        return remote;
    }
}
