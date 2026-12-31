using Burl.Core.Branches;
using Burl.Core.Operations;
using Burl.Core.Remotes;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;

namespace Burl.Core.Tests.Remotes;

public sealed class PushPreviewTests : IDisposable
{
    private readonly string _upstream = Directory.CreateTempSubdirectory("burl-upstream-").FullName;
    private readonly TestRepository _repository = TestRepository.Create();

    public PushPreviewTests()
    {
        GitCli.Expect(_upstream, null, "init", "--quiet", "--bare", "--initial-branch", "main");
        _repository.WriteFile("a.txt", "a\n").Commit("First");
        _repository.Git("remote", "add", "origin", _upstream);
    }

    public void Dispose()
    {
        _repository.Dispose();
        TestDirectory.Delete(_upstream);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static RepositoryWriter Writer => Writers.CreateTrusting();

    private async Task<PushPreview> ReadAsync(string branch, string remote = "origin")
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        return await PushPreview.ReadAsync(context, branch, remote, Token);
    }

    private async Task PushAsync(string branch, string? commit)
    {
        await using var context = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        await RemoteService.PushAsync(Writer, context, branch, "origin", commit, forceWithLease: false, progress: null, TimeSpan.FromMinutes(1), Token);
    }

    private string Upstream(params string[] arguments) => GitCli.Expect(_upstream, null, arguments).Trim();

    [Fact]
    public async Task ReadAsync_SaysWhatAPushOfANewBranchSends()
    {
        _repository.Git("push", "--quiet", "origin", "main", "main:refs/heads/team/deep");
        _repository.Git("switch", "--quiet", "--create", "feat/x");
        _repository.WriteFile("a.txt", "b\n");
        var second = _repository.Commit("Second");
        _repository.WriteFile("a.txt", "c\n");
        var third = _repository.Commit("Third: kůň");

        var preview = await ReadAsync("feat/x");

        preview.Commit.ShouldBe(third);
        preview.Addresses.ShouldBe([_upstream]);
        preview.FetchAddress.ShouldBeNull();
        preview.State.ShouldBe(RemoteBranchState.Missing);
        preview.TrackingBranch.ShouldBe("origin/feat/x");
        preview.Commits.ShouldNotBeNull().Count.ShouldBe(2);
        preview.Commits.ShouldNotBeNull().Latest.ShouldBe([new ListedCommit(third, "Alice Example", "Third: kůň"), new ListedCommit(second, "Alice Example", "Second")]);
        preview.SendsTags.ShouldBeFalse();
        Upstream("for-each-ref", "--format=%(refname)").ShouldNotContain("feat/x");

        await PushAsync("feat/x", preview.Commit);

        Upstream("rev-list", "feat/x", "--not", "main").Split('\n').ShouldBe([third, second]);
        (await ReadAsync("feat/x")).State.ShouldBe(RemoteBranchState.Same);
    }

    [Fact]
    public async Task ReadAsync_LeavesOutCommitsThatAnyBranchOfTheRemoteHas()
    {
        _repository.Git("switch", "--quiet", "--create", "feat/x");
        _repository.WriteFile("a.txt", "b\n").Commit("Second");
        _repository.Git("push", "--quiet", "origin", "feat/x:refs/heads/team/deep/one");
        _repository.Git("symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/gone");

        var preview = await ReadAsync("feat/x");

        preview.State.ShouldBe(RemoteBranchState.Missing);
        preview.Commits.ShouldNotBeNull().Count.ShouldBe(0);
        preview.Commits.ShouldNotBeNull().Latest.ShouldBeEmpty();
    }

    [Fact]
    public async Task ReadAsync_ListsTheNewestCommitsAndCountsAll()
    {
        _repository.Git("push", "--quiet", "origin", "main");
        for (var i = 1; i <= 12; i++)
        {
            _repository.WriteFile("a.txt", $"{i}\n").Commit($"Change {i}");
        }

        var preview = await ReadAsync("main");

        preview.State.ShouldBe(RemoteBranchState.Behind);
        preview.Commits.ShouldNotBeNull().Count.ShouldBe(12);
        preview.Commits.ShouldNotBeNull().Latest.Select(commit => commit.Subject).ShouldBe(Enumerable.Range(3, 10).Reverse().Select(i => $"Change {i}"));
    }

    [Fact]
    public async Task ReadAsync_SaysThatTheRemoteBranchHasOtherCommits()
    {
        _repository.WriteFile("a.txt", "theirs\n").Commit("Theirs");
        _repository.Git("push", "--quiet", "origin", "main");
        _repository.Git("reset", "--quiet", "--hard", "HEAD~1");

        (await ReadAsync("main")).State.ShouldBe(RemoteBranchState.HasOthers);
        await Should.ThrowAsync<PushRejectedException>(() => PushAsync("main", commit: null));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("+refs/heads/other:refs/remotes/origin/other")]
    public async Task ReadAsync_DoesNotGuessWhatARemoteHasThatWasNotFetched(string? refspec)
    {
        if (refspec is not null)
        {
            _repository.Git("push", "--quiet", "origin", "main:refs/heads/other");
            _repository.Git("config", "remote.origin.fetch", refspec);
            _repository.WriteFile("a.txt", "b\n").Commit("Second");
        }

        var preview = await ReadAsync("main");

        preview.State.ShouldBe(RemoteBranchState.Unknown);
        preview.TrackingBranch.ShouldBe(refspec is null ? "origin/main" : null);
        preview.Commits.ShouldNotBeNull().Latest.Select(commit => commit.Subject).ShouldBe([refspec is null ? "First" : "Second"]);
    }

    /// <summary>git can push to other addresses than it fetches from, and to several.</summary>
    [Fact]
    public async Task ReadAsync_ReadsWhereGitPushesTo()
    {
        _repository.Git("config", "remote.origin.url", "https://fetch.example.com/app.git");
        _repository.Git("config", "url.ssh://git@push.example.com/.pushInsteadOf", "https://fetch.example.com/");

        var rewritten = await ReadAsync("main");
        rewritten.Addresses.ShouldBe(["ssh://git@push.example.com/app.git"]);
        rewritten.FetchAddress.ShouldBe("https://fetch.example.com/app.git");

        _repository.Git("config", "--add", "remote.origin.pushurl", "https://alice:secret@one.example.com/app.git");
        _repository.Git("config", "--add", "remote.origin.pushurl", "https://token@two.example.com/app.git");

        (await ReadAsync("main")).Addresses.ShouldBe(["https://one.example.com/app.git", "https://two.example.com/app.git"]);
    }

    /// <summary>The refspec leaves the branch out, or writes the branches of the remote over the local ones, so nothing here stands for the remote branch.</summary>
    [Theory]
    [InlineData("^refs/heads/ma*")]
    [InlineData("+refs/*:refs/*")]
    public async Task ReadAsync_DoesNotCompareWithARefThatIsNotOfTheRemote(string refspec)
    {
        _repository.Git("push", "--quiet", "origin", "main:refs/heads/other");
        if (refspec.StartsWith('+'))
        {
            _repository.Git("config", "--unset-all", "remote.origin.fetch");
        }

        _repository.Git("config", "--add", "remote.origin.fetch", refspec);

        var preview = await ReadAsync("main");

        preview.State.ShouldBe(RemoteBranchState.Unknown);
        preview.TrackingBranch.ShouldBeNull();
    }

    [Fact]
    public async Task ReadAsync_DoesNotNeedTheCommitsWhenARefOfTheRemoteIsDamaged()
    {
        Assert.SkipWhen(Directory.Exists(_repository.FullPath(".git/reftable")), "The refs are in no files.");
        _repository.Git("push", "--quiet", "origin", "main:refs/heads/other");
        _repository.Git("commit", "--quiet", "--allow-empty", "--message", "Later");
        File.WriteAllText(_repository.FullPath(".git/refs/remotes/origin/bad"), new string('1', 40) + "\n");

        var preview = await ReadAsync("main");

        preview.State.ShouldBe(RemoteBranchState.Missing);
        (preview.Commits?.Count ?? 1).ShouldBe(1, "Older git leaves the damaged ref out.");
        await PushAsync("main", preview.Commit);
        Upstream("rev-parse", "main").ShouldBe(preview.Commit);
    }

    [Fact]
    public async Task ReadAsync_SaysThatTagsGoAlong()
    {
        _repository.Git("tag", "--annotate", "--message", "One", "v1");
        _repository.Git("config", "push.followTags", "true");

        (await ReadAsync("main")).SendsTags.ShouldBeTrue();
        await PushAsync("main", commit: null);
        Upstream("tag").ShouldBe("v1");

        _repository.Git("config", "push.followTags", "false");
        (await ReadAsync("main")).SendsTags.ShouldBeFalse();
    }

    [Fact]
    public async Task ReadAsync_RefusesWhatCannotBePushed()
    {
        _repository.Git("branch", "other");

        await Should.ThrowAsync<BranchChangedException>(() => ReadAsync("other"));
        await Should.ThrowAsync<ArgumentException>(() => ReadAsync("main", "missing"));

        _repository.Git("switch", "--quiet", "--orphan", "empty");
        await Should.ThrowAsync<NoCurrentBranchException>(() => ReadAsync("empty"));
    }

    [Fact]
    public async Task PushAsync_SendsNothingWhenTheBranchHasMovedSinceItWasShown()
    {
        var shown = (await ReadAsync("main")).Commit;
        _repository.WriteFile("a.txt", "b\n").Commit("Second");

        var moved = await Should.ThrowAsync<BranchMovedException>(() => PushAsync("main", shown));

        moved.Branch.ShouldBe("main");
        moved.Message.ShouldContain("not pushed");
        Upstream("for-each-ref").ShouldBeEmpty();
        _repository.TryGit("config", "branch.main.remote").ExitCode.ShouldBe(1);
    }
}
