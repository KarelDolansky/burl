using Burl.Core.Branches;
using Burl.Core.Committing;
using Burl.Core.Files;
using Burl.Core.History;
using Burl.Core.Models;
using Burl.Core.Operations;
using Burl.Core.Refs;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;
using CommitService = Burl.Core.Committing.CommitService;

namespace Burl.Core.Tests.Repositories;

/// <summary>After a power failure git cannot read the commit that is checked out.</summary>
public sealed class UnreadableHeadTests : IDisposable
{
    public enum Damage
    {
        EmptyRef,
        RefOfZeros,
        RefOfNoCommit,
        LostRef,
        EmptyCommit,
        CommitOfZeros,
        DeletedCommit,
        DeletedTree,
        DeletedDirectory,
    }

    private readonly TestRepository _repository = TestRepository.Create();
    private readonly RepositoryWriter _writer = Writers.CreateTrusting();
    private readonly string _first;

    public UnreadableHeadTests()
    {
        _repository.Git("config", "user.name", "Alice Example");
        _repository.Git("config", "user.email", "alice@example.com");
        _repository.WriteFile("a.txt", "one\n").WriteFile("folder/b.txt", "one\n");
        _first = _repository.Commit("One");
        _repository.WriteFile("a.txt", "two\n").WriteFile("folder/b.txt", "two\n").Commit("Two");
        _repository.WriteFile("a.txt", "mine\n").WriteFile("folder/staged.txt", "staged\n").Git("add", "folder/staged.txt");
    }

    public static TheoryData<Damage> AllDamage => [.. Enum.GetValues<Damage>()];

    public static TheoryData<Damage> DamagedRefs => [Damage.EmptyRef, Damage.RefOfZeros, Damage.LostRef];

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Task<RepositoryContext> OpenAsync() => Infrastructure.Repositories.OpenAsync(_repository.Path);

    private string Read(string path) => File.ReadAllText(_repository.FullPath(path));

    private void Apply(Damage damage)
    {
        switch (damage)
        {
            case Damage.EmptyRef:
                WriteRef(string.Empty);
                break;
            case Damage.RefOfZeros:
                WriteRef(new string('\0', 41));
                break;
            case Damage.RefOfNoCommit:
                WriteRef(new string('1', _first.Length) + "\n");
                break;
            case Damage.LostRef:
                Assert.SkipUnless(_repository.HasRefFiles, "The refs are not in files.");
                File.Delete(_repository.FullPath(".git/refs/heads/main"));
                break;
            case Damage.EmptyCommit:
                _repository.DamageObject(_repository.Git("rev-parse", "HEAD"), ObjectDamage.Empty);
                break;
            case Damage.CommitOfZeros:
                _repository.DamageObject(_repository.Git("rev-parse", "HEAD"), ObjectDamage.Zeros);
                break;
            case Damage.DeletedCommit:
                _repository.DamageObject(_repository.Git("rev-parse", "HEAD"), ObjectDamage.Deleted);
                break;
            case Damage.DeletedTree:
                _repository.DamageObject(_repository.Git("rev-parse", "HEAD^{tree}"), ObjectDamage.Deleted);
                break;
            case Damage.DeletedDirectory:
                _repository.DamageObject(_repository.Git("rev-parse", "HEAD:folder"), ObjectDamage.Deleted);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(damage), damage, null);
        }
    }

    private void WriteRef(string content)
    {
        Assert.SkipUnless(_repository.HasRefFiles, "The refs are not in files.");
        _repository.WriteFile(".git/refs/heads/main", content);
    }

    [Theory]
    [MemberData(nameof(AllDamage))]
    public async Task Status_SaysThatTheLastCommitCannotBeRead(Damage damage)
    {
        Apply(damage);
        await using var context = await OpenAsync();

        (await Should.ThrowAsync<HeadUnreadableException>(() => StatusService.GetStatusAsync(context, Token))).Branch.ShouldBe("main");
        if (damage is not (Damage.DeletedTree or Damage.DeletedDirectory))
        {
            await Should.ThrowAsync<HeadUnreadableException>(() => TreeService.ListAsync(context, revision: null, directory: null, Token));
        }
    }

    [Fact]
    public async Task Status_SaysThatADetachedHeadCannotBeRead()
    {
        _repository.Git("switch", "--quiet", "--detach");
        Apply(Damage.DeletedCommit);
        await using var context = await OpenAsync();

        (await Should.ThrowAsync<HeadUnreadableException>(() => StatusService.GetStatusAsync(context, Token))).Branch.ShouldBeNull();
    }

    [Theory]
    [InlineData("new")]
    [InlineData("(unknown)")]
    public async Task Status_ShowsABranchWithoutCommits(string branch)
    {
        _repository.Git("symbolic-ref", "HEAD", $"refs/heads/{branch}");
        await using var context = await OpenAsync();

        var status = await StatusService.GetStatusAsync(context, Token);

        (status.Branch.Head, status.Branch.IsUnborn).ShouldBe((branch, true));
    }

    [Theory]
    [MemberData(nameof(DamagedRefs))]
    public async Task Unstage_DoesNotTakeFilesOutOfTheIndex(Damage damage)
    {
        Apply(damage);
        var before = _repository.Git("ls-files", "--stage");
        await using var context = await OpenAsync();

        await Should.ThrowAsync<HeadUnreadableException>(() => StagingService.UnstageAsync(_writer, context, ["folder/b.txt"], Token));

        _repository.Git("ls-files", "--stage").ShouldBe(before);
    }

    [Theory]
    [MemberData(nameof(DamagedRefs))]
    public async Task Commit_DoesNotBeginANewHistory(Damage damage)
    {
        Apply(damage);
        await using var context = await OpenAsync();

        (await Should.ThrowAsync<HeadUnreadableException>(() =>
            CommitService.CommitAsync(_writer, context, "main", seen: null, "Three", amends: null, TimeSpan.FromMinutes(1), Token))).Branch.ShouldBe("main");

        _repository.TryGit("rev-parse", "--verify", "HEAD").ExitCode.ShouldNotBe(0);
    }

    [Fact]
    public async Task Commit_BeginsTheHistoryOfANewBranch()
    {
        _repository.Git("symbolic-ref", "HEAD", "refs/heads/new");
        await using var context = await OpenAsync();

        await CommitService.CommitAsync(_writer, context, "new", seen: null, "Three", amends: null, TimeSpan.FromMinutes(1), Token);

        _repository.Git("log", "--format=%s").ShouldBe("Three");
    }

    [Theory]
    [MemberData(nameof(AllDamage))]
    public async Task TheHistoryShowsTheOtherBranches(Damage damage)
    {
        _repository.Git("branch", "topic", _first);
        Apply(damage);
        await using var context = await OpenAsync();
        var all = new LogQuery { AllRefs = true };

        var page = await HistoryService.GetLogAsync(context, all, new HistoryOptions(), new HistoryCache(), Token);
        var found = await HistoryService.GetLogAsync(context, all with { Text = new TextFilter("One") }, new HistoryOptions(), new HistoryCache(), Token);

        page.Commits.Select(commit => commit.Id).ShouldContain(_first);
        found.Commits.Select(commit => commit.Id).ShouldBe([_first]);
        (await RefService.ListAsync(context, Token)).Refs.Select(r => r.Name).ShouldContain("topic");
    }

    [Theory]
    [MemberData(nameof(AllDamage))]
    public async Task ABranchFromAnEarlierCommit_KeepsTheFilesAndWhatIsStaged(Damage damage)
    {
        Apply(damage);
        var index = _repository.Git("ls-files", "--stage");
        await using var context = await OpenAsync();
        if (damage is not (Damage.DeletedTree or Damage.DeletedDirectory))
        {
            (await LostCommitService.ListAsync(context, Token)).ShouldContain(lost => lost.Commit.Id == _first || lost.Commit.Parents.Contains(_first));
        }

        await BranchService.CreateAsync(_writer, context, "rescued", _first, switchTo: true, leftCommit: null, Token);

        var status = await StatusService.GetStatusAsync(context, Token);
        (status.Branch.Head, status.Branch.Commit).ShouldBe(("rescued", _first));
        _repository.Git("ls-files", "--stage").ShouldBe(index);
        (Read("a.txt"), Read("folder/b.txt"), Read("folder/staged.txt")).ShouldBe(("mine\n", "two\n", "staged\n"));
        status.Entries.Select(entry => (entry.Path, entry.Index, entry.Worktree)).ShouldBe(
        [
            ("a.txt", FileChange.Modified, FileChange.Modified),
            ("folder/b.txt", FileChange.Modified, FileChange.Unmodified),
            ("folder/staged.txt", FileChange.Added, FileChange.Unmodified),
        ]);
    }

    [Fact]
    public async Task LostCommitsAreFoundWhenTheEndOfTheReflogIsDamagedToo()
    {
        var last = _repository.Git("rev-parse", "HEAD");
        Apply(Damage.EmptyRef);
        await using (var reflog = new FileStream(_repository.FullPath(".git/logs/HEAD"), FileMode.Append))
        {
            reflog.Write(new byte[100]);
        }

        await using var context = await OpenAsync();

        (await LostCommitService.ListAsync(context, Token)).ShouldHaveSingleItem().Commit.Id.ShouldBe(last);
    }

    [Fact]
    public async Task NoBranchIsCreatedAtACommitThatCannotBeReadEither()
    {
        _repository.DamageObject(_repository.Git("rev-parse", $"{_first}:folder"), ObjectDamage.Deleted);
        Apply(Damage.DeletedCommit);
        var last = _repository.Git("rev-parse", "HEAD");
        await using var context = await OpenAsync();

        await Should.ThrowAsync<GitRefusedException>(() =>
            BranchService.CreateAsync(_writer, context, "rescued", _first, switchTo: true, leftCommit: null, Token));

        _repository.Git("rev-parse", "HEAD").ShouldBe(last);
        _repository.TryGit("rev-parse", "--verify", "refs/heads/rescued").ExitCode.ShouldNotBe(0);
    }

    [Fact]
    public async Task NoBranchIsCreatedForAnUnreadableHead_DuringAnOperation()
    {
        Assert.SkipUnless(_repository.HasRefFiles, "MERGE_HEAD is not in a file.");
        _repository.Git("commit", "--quiet", "--all", "--message", "Three");
        var last = _repository.Git("rev-parse", "HEAD");
        _repository.WriteFile(".git/MERGE_HEAD", _first + "\n");
        _repository.DamageObject(last, ObjectDamage.Deleted);
        await using var context = await OpenAsync();

        await Should.ThrowAsync<OperationInProgressException>(() =>
            BranchService.CreateAsync(_writer, context, "rescued", _first, switchTo: true, leftCommit: null, Token));

        _repository.Git("rev-parse", "HEAD").ShouldBe(last);
        _repository.TryGit("rev-parse", "--verify", "refs/heads/rescued").ExitCode.ShouldNotBe(0);
    }

    [Fact]
    public async Task ATerminalThatRepairedTheBranchMeanwhile_IsLeftAlone()
    {
        var last = _repository.Git("rev-parse", "HEAD");
        Apply(Damage.EmptyRef);
        using var runner = new ObservedGitRunner(Runners.Create())
        {
            Meanwhile = request =>
            {
                if (request.Arguments[0] == "update-ref")
                {
                    WriteRef(last + "\n");
                }
            },
        };
        await using var context = await OpenAsync();

        await Should.ThrowAsync<HeadMovedException>(() =>
            BranchService.CreateAsync(Writers.CreateTrusting(runner: runner), context, "rescued", _first, switchTo: true, leftCommit: null, Token));

        _repository.Git("symbolic-ref", "HEAD").ShouldBe("refs/heads/main");
    }
}
