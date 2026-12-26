using Burl.Core.Committing;
using Burl.Core.Git;
using Burl.Core.History;
using Burl.Core.Refs;
using Burl.Core.Repositories;
using Burl.Testing;

namespace Burl.Core.Tests.Refs;

public sealed class UnreadableRefServiceTests : IDisposable
{
    public enum Damage
    {
        EmptyRefFile,
        CopyOfARefFile,
        DeletedCommit,
        EmptyCommitFile,
        TagOfADeletedCommit,
        TagOfATagOfADeletedCommit,
    }

    public static TheoryData<Damage> AllDamage => [.. Enum.GetValues<Damage>()];

    private readonly TestRepository _repository = TestRepository.Create();
    private readonly string _first;
    private readonly string _second;

    public UnreadableRefServiceTests()
    {
        _repository.WriteFile("a.txt", "one\n");
        _first = _repository.Commit("One");
        _repository.WriteFile("a.txt", "two\n");
        _second = _repository.Commit("Two");
        _repository.Git("branch", "older", _first);
        _repository.Git("tag", "--annotate", "--message", "Release", "v1.0", _first);
        _repository.Git("update-ref", "refs/remotes/origin/main", _first);
    }

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Task<RepositoryContext> OpenAsync() => Infrastructure.Repositories.OpenAsync(_repository.Path);

    /// <returns>The ref that cannot be read then.</returns>
    private UnreadableRef Apply(Damage damage)
    {
        switch (damage)
        {
            case Damage.EmptyRefFile:
                Assert.SkipUnless(_repository.HasRefFiles, "The refs are not in files.");
                _repository.WriteFile(".git/refs/heads/broken", string.Empty);
                return new UnreadableRef("refs/heads/broken", UnreadableRefReason.Damaged);
            case Damage.CopyOfARefFile:
                Assert.SkipUnless(_repository.HasRefFiles, "The refs are not in files.");
                _repository.WriteFile(".git/refs/heads/main (copy [1])", _second + "\n");
                return new UnreadableRef("refs/heads/main (copy [1])", UnreadableRefReason.InvalidName);
            default:
                var commit = _repository.Git("commit-tree", "-p", _second, "-m", "Lost with its file", "HEAD^{tree}");
                var name = "refs/heads/broken";
                if (damage == Damage.TagOfADeletedCommit)
                {
                    name = "refs/tags/broken";
                    _repository.Git("tag", "--annotate", "--message", "Of the commit", "broken", commit);
                }
                else if (damage == Damage.TagOfATagOfADeletedCommit)
                {
                    name = "refs/tags/broken";
                    _repository.Git("tag", "--annotate", "--message", "Of the commit", "inner", commit);
                    _repository.Git("tag", "--annotate", "--message", "Of the tag", "broken", "inner");
                    _repository.Git("tag", "--delete", "inner");
                }
                else
                {
                    _repository.Git("update-ref", name, commit);
                }

                _repository.DamageObject(commit, damage == Damage.EmptyCommitFile ? ObjectDamage.Empty : ObjectDamage.Deleted);
                return new UnreadableRef(name, UnreadableRefReason.MissingObject);
        }
    }

    [Theory]
    [MemberData(nameof(AllDamage))]
    public async Task TheOtherRefsAreListedNextToADamagedOne(Damage damage)
    {
        Assert.SkipWhen(
            damage == Damage.TagOfATagOfADeletedCommit && Infrastructure.InstalledGit.Version < new GitVersion(2, 44, 0),
            "Older git lists a tag of a tag without looking where that one leads.");
        await using var context = await OpenAsync();
        var readable = await RefService.ListAsync(context, Token);
        var broken = Apply(damage);

        var list = await RefService.ListAsync(context, Token);

        readable.Unreadable.ShouldBeEmpty();
        readable.Refs.Select(r => r.FullName).ShouldBe(["refs/heads/main", "refs/heads/older", "refs/remotes/origin/main", "refs/tags/v1.0"]);
        list.Refs.ShouldBe(readable.Refs);
        list.Unreadable.ShouldBe([broken]);
    }

    [Theory]
    [MemberData(nameof(AllDamage))]
    public async Task TheHistoryOfAllRefsLeavesOutADamagedOne(Damage damage)
    {
        Apply(damage);
        await using var context = await OpenAsync();
        var all = new LogQuery { AllRefs = true };

        var page = await HistoryService.GetLogAsync(context, all, new HistoryOptions(), new HistoryCache(), Token);
        var next = await HistoryService.GetLogAsync(context, all with { Skip = 1 }, new HistoryOptions(), new HistoryCache(), Token);
        var found = await HistoryService.GetLogAsync(context, all with { Text = new TextFilter("One") }, new HistoryOptions(), new HistoryCache(), Token);

        page.Commits.Select(commit => commit.Id).ShouldBe([_second, _first]);
        next.Commits.Select(commit => commit.Id).ShouldBe([_first]);
        found.Commits.Select(commit => commit.Id).ShouldBe([_first]);
        (await AuthorService.ListAsync(context, Token)).All.ShouldHaveSingleItem().Commits.ShouldBe(2);
    }

    [Theory]
    [MemberData(nameof(AllDamage))]
    public async Task LostCommitsAreFoundNextToADamagedRef(Damage damage)
    {
        _repository.Git("reset", "--quiet", "--hard", _first);
        Apply(damage);
        await using var context = await OpenAsync();

        (await LostCommitService.ListAsync(context, Token)).ShouldHaveSingleItem().Commit.Id.ShouldBe(_second);
    }

    [Theory]
    [InlineData(ObjectDamage.Empty)]
    [InlineData(ObjectDamage.Zeros)]
    [InlineData(ObjectDamage.Deleted)]
    public async Task LostCommitsAreFoundWithoutTheLastCommitOfTheBranch(ObjectDamage damage)
    {
        var last = _repository.Commit("Three");
        _repository.DamageObject(last, damage);
        await using var context = await OpenAsync();

        (await LostCommitService.ListAsync(context, Token)).ShouldHaveSingleItem().Commit.Id.ShouldBe(_second);
    }

    [Fact]
    public async Task LostCommitsThatCannotBeCheckedOut_AreLeftOutNextToADamagedOne()
    {
        _repository.WriteFile("a.txt", "three\n");
        _repository.Commit("Three");
        _repository.DamageObject(_repository.Git("rev-parse", "HEAD^{tree}"), ObjectDamage.Empty);
        var last = _repository.Git("commit-tree", "-p", "HEAD", "-m", "Four", _first + "^{tree}");
        _repository.Git("update-ref", "HEAD", last);
        _repository.DamageObject(last, ObjectDamage.Empty);
        await using var context = await OpenAsync();

        (await LostCommitService.ListAsync(context, Token)).ShouldHaveSingleItem().Commit.Id.ShouldBe(_second);
    }

    [Fact]
    public async Task LostCommitsAreFoundWithADamagedStash()
    {
        _repository.WriteFile("a.txt", "stashed\n");
        _repository.Git("stash", "push", "--quiet");
        _repository.DamageObject(_repository.Git("rev-parse", "refs/stash"), ObjectDamage.Deleted);
        _repository.Git("reset", "--quiet", "--hard", _first);
        await using var context = await OpenAsync();

        (await LostCommitService.ListAsync(context, Token)).ShouldContain(lost => lost.Commit.Id == _second);
    }

    [Fact]
    public async Task ADamagedRemoteBranchMayHaveTheCommitToUndo()
    {
        var other = _repository.Git("commit-tree", "-m", "Lost with its file", "HEAD^{tree}");
        _repository.Git("update-ref", "refs/remotes/origin/broken", other);
        _repository.DamageObject(other, ObjectDamage.Deleted);
        await using var context = await OpenAsync();

        var published = await Should.ThrowAsync<CommitPublishedException>(() =>
            UndoCommitService.UndoAsync(Infrastructure.Writers.Create(), context, "main", _second, evenIfPublished: false, Token));
        (published.RemoteBranch, published.IsUnreadable).ShouldBe(("origin/broken", true));
        _repository.Git("rev-parse", "HEAD").ShouldBe(_second);

        await UndoCommitService.UndoAsync(Infrastructure.Writers.Create(), context, "main", _second, evenIfPublished: true, Token);
        _repository.Git("rev-parse", "HEAD").ShouldBe(_first);
    }

    [Fact]
    public async Task ADamagedLocalBranchSaysNothingAboutPublishedCommits()
    {
        var other = _repository.Git("commit-tree", "-m", "Lost with its file", "HEAD^{tree}");
        _repository.Git("update-ref", "refs/heads/broken", other);
        _repository.DamageObject(other, ObjectDamage.Deleted);
        await using var context = await OpenAsync();

        await UndoCommitService.UndoAsync(Infrastructure.Writers.Create(), context, "main", _second, evenIfPublished: false, Token);

        _repository.Git("rev-parse", "HEAD").ShouldBe(_first);
    }

    [Fact]
    public async Task APublishedCommitIsFoundNextToADamagedRemoteBranch()
    {
        var other = _repository.Git("commit-tree", "-m", "Lost with its file", "HEAD^{tree}");
        _repository.Git("update-ref", "refs/remotes/origin/broken", other);
        _repository.Git("update-ref", "refs/remotes/origin/main", _second);
        _repository.DamageObject(other, ObjectDamage.Deleted);
        await using var context = await OpenAsync();

        var published = await Should.ThrowAsync<CommitPublishedException>(() =>
            UndoCommitService.UndoAsync(Infrastructure.Writers.Create(), context, "main", _second, evenIfPublished: false, Token));
        (published.RemoteBranch, published.IsUnreadable).ShouldBe(("origin/main", false));
    }
}
