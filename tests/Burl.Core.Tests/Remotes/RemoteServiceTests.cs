using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Burl.Core.Branches;
using Burl.Core.Committing;
using Burl.Core.Git;
using Burl.Core.Operations;
using Burl.Core.Remotes;
using Burl.Core.Repositories;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Trust;
using Burl.Core.Writing;
using Burl.Testing;
using NSubstitute;

namespace Burl.Core.Tests.Remotes;

public sealed class RemoteServiceTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);
    private readonly string _upstream;
    private readonly TestRepository _local = TestRepository.Create();
    private readonly TestRepository _other = TestRepository.Create();
    private readonly string _first;

    public RemoteServiceTests()
    {
        _upstream = Directory.CreateTempSubdirectory("burl-upstream-").FullName;
        GitCli.Expect(_upstream, null, "init", "--quiet", "--bare", "--initial-branch", "main");

        _local.WriteFile("a.txt", "a\n");
        _first = _local.Commit("First");
        foreach (var repository in (TestRepository[])[_local, _other])
        {
            repository.Git("config", "user.name", "Alice Example");
            repository.Git("config", "user.email", "alice@example.com");
            repository.Git("remote", "add", "origin", _upstream);
        }

        _local.Git("push", "--quiet", "--set-upstream", "origin", "main");
        _other.Git("fetch", "--quiet", "origin");
        _other.Git("reset", "--quiet", "--hard", "origin/main");
        _other.Git("branch", "--quiet", "--set-upstream-to", "origin/main");
    }

    public void Dispose()
    {
        _local.Dispose();
        _other.Dispose();
        TestDirectory.Delete(_upstream);
    }

    private static readonly string[] OwnRefs = ["refs/heads/topic", "refs/heads/only-here", "refs/heads/work", "refs/tags/own", "HEAD"];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The upstream is a repository on this machine, so both working copies are trusted.</summary>
    private static RepositoryWriter Writer => Writers.CreateTrusting();

    /// <summary>A commit that is nowhere else, on branches the remote has and does not have, on the current one and under a tag.</summary>
    private string CommitOnOwnBranches()
    {
        _local.Git("switch", "--quiet", "--create", "topic");
        _local.WriteFile("own.txt", "own\n");
        var own = _local.Commit("Own");
        _local.Git("branch", "only-here");
        _local.Git("switch", "--quiet", "--create", "work");
        _local.Git("tag", "own");
        return own;
    }

    private string PushFromOther(string file, string content)
    {
        _other.WriteFile(file, content);
        var commit = _other.Commit("Other " + file);
        _other.Git("push", "--quiet", "origin", "main");
        return commit;
    }

    [Fact]
    public async Task ListAsync_ListsRemotesWithoutCredentialsInTheirUrls()
    {
        _local.Git("remote", "add", "mirror", "https://alice:secret@example.com/repo.git");
        _local.Git("remote", "add", "server", "ssh://git@example.com/repo.git");

        var remotes = await RemoteService.ListAsync(Runners.Create(), _local.Path, Token);

        remotes.ShouldBe(
        [
            new RemoteInfo("origin", _upstream),
            new RemoteInfo("mirror", "https://example.com/repo.git"),
            new RemoteInfo("server", "ssh://git@example.com/repo.git"),
        ]);
    }

    [Fact]
    public async Task FetchAsync_FetchesTheRemoteAndReportsGitsProgress()
    {
        var pushed = PushFromOther("b.txt", "b\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);
        var progress = new ProgressLines();

        await RemoteService.FetchAsync(Writer, context, "origin", progress, Timeout, Token);

        _local.Git("rev-parse", "refs/remotes/origin/main").ShouldBe(pushed);
        _local.Git("rev-parse", "HEAD").ShouldBe(_first);
        var lines = progress.Lines;
        lines.ShouldContain(line => line.Contains("objects", StringComparison.Ordinal));
        lines.ShouldAllBe(line => !line.Contains('\r') && !line.Contains('\n'));
        lines.Select(RemoteProgress.Parse).ShouldContain(line => line.Percent == 100);
        RemoteProgress.Parse(lines.First(line => !line.Contains('%', StringComparison.Ordinal))).Percent.ShouldBeNull();
    }

    [Fact]
    public async Task FetchAsync_WithoutARemoteFetchesAllAndRefusesUnknownRemotes()
    {
        var pushed = PushFromOther("b.txt", "b\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        await RemoteService.FetchAsync(Writer, context, remote: null, progress: null, Timeout, Token);

        _local.Git("rev-parse", "refs/remotes/origin/main").ShouldBe(pushed);
        await Should.ThrowAsync<ArgumentException>(() =>
            RemoteService.FetchAsync(Writer, context, "missing", progress: null, Timeout, Token));
        await Should.ThrowAsync<ArgumentException>(() =>
            RemoteService.FetchAsync(Writer, context, _upstream, progress: null, Timeout, Token));
    }

    [Fact]
    public async Task FetchInBackgroundAsync_FetchesAllRemotesAndLeavesFetchHeadAlone()
    {
        var pushed = PushFromOther("b.txt", "b\n");
        _local.Git("remote", "add", "second", _upstream);
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        (await RemoteService.FetchInBackgroundAsync(Writer, context, Timeout, Token)).ShouldBeTrue();

        _local.Git("rev-parse", "refs/remotes/origin/main").ShouldBe(pushed);
        _local.Git("rev-parse", "refs/remotes/second/main").ShouldBe(pushed);
        File.Exists(Path.Combine(_local.GitDirectory, "FETCH_HEAD")).ShouldBeFalse();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task FetchInBackgroundAsync_WritesOnlyBranchesOfTheRemote(bool prunes, bool tracks)
    {
        var pushed = PushFromOther("b.txt", "b\n");
        _other.Git("tag", "new");
        _other.Git("push", "--quiet", "origin", "new", "main:refs/heads/topic");
        var own = CommitOnOwnBranches();
        _local.Git("update-ref", "refs/remotes/origin/stale", own);
        _local.Git("config", "--unset-all", "remote.origin.fetch");
        string[] refspecs = [.. tracks ? ["+refs/heads/*:refs/remotes/origin/*"] : Array.Empty<string>(), "+refs/heads/*:refs/heads/*", "+refs/tags/*:refs/tags/*"];
        foreach (var refspec in refspecs)
        {
            _local.Git("config", "--add", "remote.origin.fetch", refspec);
        }

        _local.Git("config", "fetch.prune", prunes ? "true" : "false");
        _local.Git("config", "fetch.pruneTags", "true");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        (await RemoteService.FetchInBackgroundAsync(Writer, context, Timeout, Token)).ShouldBeTrue();

        foreach (var branch in OwnRefs)
        {
            _local.Git("rev-parse", branch + "^{commit}").ShouldBe(own);
        }

        _local.Git("rev-parse", "refs/remotes/origin/main").ShouldBe(tracks ? pushed : _first);
        _local.TryGit("rev-parse", "--verify", "--quiet", "refs/tags/new").ExitCode.ShouldBe(tracks ? 0 : 1);
        _local.TryGit("rev-parse", "--verify", "--quiet", "refs/remotes/origin/stale").ExitCode.ShouldBe(tracks && prunes ? 1 : 0);
    }

    [Fact]
    public async Task FetchInBackgroundAsync_KeepsTagsOfTheUser()
    {
        var pushed = PushFromOther("b.txt", "b\n");
        var own = CommitOnOwnBranches();
        _local.Git("config", "fetch.prune", "true");
        _local.Git("config", "fetch.pruneTags", "true");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        (await RemoteService.FetchInBackgroundAsync(Writer, context, Timeout, Token)).ShouldBeTrue();

        _local.Git("rev-parse", "refs/remotes/origin/main").ShouldBe(pushed);
        _local.Git("rev-parse", "refs/tags/own^{commit}").ShouldBe(own);
    }

    [Theory]
    [InlineData("+refs/heads/*:refs/heads/*", false)]
    [InlineData("+refs/heads/topic:topic", false)]
    [InlineData("refs/heads/*:refs/heads/*", true)]
    [InlineData("+refs/*:refs/*", false)]
    public async Task AFetchAndAPullThatCouldOverwriteLocalBranchesAreRefused(string refspec, bool prunes)
    {
        _other.Git("push", "--quiet", "origin", "main:refs/heads/topic");
        var own = CommitOnOwnBranches();
        _local.Git("branch", "--set-upstream-to=origin/main");
        _local.Git("config", "--add", "remote.origin.fetch", refspec);
        _local.Git("config", "remote.origin.prune", prunes ? "true" : "false");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        (await Should.ThrowAsync<FetchOverwritesBranchesException>(() => RemoteService.FetchAsync(Writer, context, "origin", progress: null, Timeout, Token)))
            .Message.ShouldContain(refspec);
        await Should.ThrowAsync<FetchOverwritesBranchesException>(() => RemoteService.FetchAsync(Writer, context, remote: null, progress: null, Timeout, Token));
        await Should.ThrowAsync<FetchOverwritesBranchesException>(() =>
            RemoteService.PullAsync(Writer, context, branch: null, PullMode.Merge, progress: null, Timeout, Token));

        foreach (var branch in OwnRefs)
        {
            _local.Git("rev-parse", branch + "^{commit}").ShouldBe(own);
        }
    }

    [Fact]
    public async Task AFetchThatOnlyFastForwardsALocalBranchRuns()
    {
        _local.Git("branch", "topic", _first);
        var pushed = PushFromOther("b.txt", "b\n");
        _other.Git("push", "--quiet", "origin", "main:refs/heads/topic");
        _local.Git("config", "--add", "remote.origin.fetch", "refs/heads/topic:refs/heads/topic");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        await RemoteService.FetchAsync(Writer, context, "origin", progress: null, Timeout, Token);

        _local.Git("rev-parse", "refs/heads/topic").ShouldBe(pushed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFetchOfAMirrorRunsWhileNoWorktreeHasItsBranches(bool hasWorktree)
    {
        var directory = Directory.CreateTempSubdirectory("burl-mirror-");
        try
        {
            var mirror = Path.Combine(directory.FullName, "mirror.git");
            GitCli.Expect(directory.FullName, null, "clone", "--quiet", "--mirror", _upstream, mirror);
            if (hasWorktree)
            {
                GitCli.Expect(mirror, null, "worktree", "add", "--quiet", "-b", "work", Path.Combine(directory.FullName, "work"), "main");
            }

            var pushed = PushFromOther("b.txt", "b\n");
            await using var context = await Infrastructure.Repositories.OpenAsync(mirror);

            var fetch = RemoteService.FetchAsync(Writer, context, "origin", progress: null, Timeout, Token);

            if (hasWorktree)
            {
                await Should.ThrowAsync<FetchOverwritesBranchesException>(() => fetch);
            }
            else
            {
                await fetch;
            }

            GitCli.Expect(mirror, null, "rev-parse", "refs/heads/main").Trim().ShouldBe(hasWorktree ? _first : pushed);
        }
        finally
        {
            TestDirectory.Delete(directory.FullName);
        }
    }

    [Fact]
    public async Task FetchInBackgroundAsync_FetchesOneRemoteAfterAnotherWithAnOlderGit()
    {
        var pushed = PushFromOther("b.txt", "b\n");
        _local.Git("remote", "add", "broken", Path.Combine(_local.Path, "missing"));
        _local.Git("remote", "add", "second", _upstream);
        _local.Git("remote", "add", "skipped", _upstream);
        _local.Git("config", "remote.skipped.skipFetchAll", "true");
        await using var opened = await Infrastructure.Repositories.OpenAsync(_local.Path);
        var context = opened with { Capabilities = new GitCapabilities(new GitVersion(2, 40, 1)) };

        var refused = await Should.ThrowAsync<GitRefusedException>(() => RemoteService.FetchInBackgroundAsync(Writer, context, Timeout, Token));

        refused.Output.ShouldContain("missing");
        _local.Git("for-each-ref", "--format=%(objectname) %(refname)", "refs/remotes/*/main")
            .ShouldBe($"{pushed} refs/remotes/origin/main\n{pushed} refs/remotes/second/main");
        File.Exists(Path.Combine(_local.GitDirectory, "FETCH_HEAD")).ShouldBeFalse();
    }

    [Fact]
    public async Task FetchInBackgroundAsync_NeverPrompts()
    {
        var environment = Path.Combine(_local.GitDirectory, "ssh-environment");
        _local.Git("remote", "set-url", "origin", "ssh://git@example.invalid/repo.git");
        _local.Git("config", "core.sshCommand", "env > .git/ssh-environment; false");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        await Should.ThrowAsync<GitRefusedException>(() => RemoteService.FetchInBackgroundAsync(Writer, context, Timeout, Token));

        var lines = await File.ReadAllLinesAsync(environment, Token);
        lines.ShouldContain("SSH_ASKPASS_REQUIRE=never");
        lines.ShouldContain("GCM_INTERACTIVE=never");
        lines.ShouldContain("GIT_TERMINAL_PROMPT=0");
        lines.ShouldNotContain(line => line.StartsWith("GIT_ASKPASS=", StringComparison.Ordinal) && line.Length > "GIT_ASKPASS=".Length);
    }

    [Fact]
    public async Task PullAsync_FastForwards()
    {
        var pushed = PushFromOther("b.txt", "b\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        var result = await RemoteService.PullAsync(Writer, context, branch: null, PullMode.Default, progress: null, Timeout, Token);

        result.StoppedIn.ShouldBeNull();
        _local.Git("rev-parse", "HEAD").ShouldBe(pushed);
        File.ReadAllText(_local.FullPath("b.txt")).ShouldBe("b\n");
    }

    [Fact]
    public async Task PullAsync_OnlyFastForwardsUnlessTheUserChoosesMerge()
    {
        var pushed = PushFromOther("b.txt", "b\n");
        _local.WriteFile("c.txt", "c\n");
        var local = _local.Commit("Local");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        var refused = await Should.ThrowAsync<PullNotFastForwardException>(() =>
            RemoteService.PullAsync(Writer, context, branch: null, PullMode.Default, progress: null, Timeout, Token));
        refused.Output.ShouldContain("fast-forward");
        _local.Git("rev-parse", "HEAD").ShouldBe(local);

        var result = await RemoteService.PullAsync(Writer, context, branch: null, PullMode.Merge, progress: null, Timeout, Token);

        result.StoppedIn.ShouldBeNull();
        _local.Git("rev-parse", "HEAD^1").ShouldBe(local);
        _local.Git("rev-parse", "HEAD^2").ShouldBe(pushed);
    }

    [Fact]
    public async Task PullAsync_RebasesWhenChosenOrConfigured()
    {
        var pushed = PushFromOther("b.txt", "b\n");
        _local.WriteFile("c.txt", "c\n");
        _local.Commit("Local");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        await RemoteService.PullAsync(Writer, context, branch: null, PullMode.Rebase, progress: null, Timeout, Token);

        _local.Git("rev-parse", "HEAD~1").ShouldBe(pushed);
        _local.Git("log", "-1", "--format=%s").ShouldBe("Local");

        var second = PushFromOther("d.txt", "d\n");
        _local.Git("config", "pull.rebase", "true");

        await RemoteService.PullAsync(Writer, context, branch: null, PullMode.Default, progress: null, Timeout, Token);

        _local.Git("rev-parse", "HEAD~1").ShouldBe(second);
        _local.Git("rev-list", "--merges", "--count", "HEAD").ShouldBe("0");
    }

    [Fact]
    public async Task PullAsync_KeepsTheWholeMessageOfACommitWhoseRebaseStopped()
    {
        PushFromOther("a.txt", "theirs\n");
        _local.WriteFile("a.txt", "ours\n");
        _local.Commit("#12 Ours");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        (await RemoteService.PullAsync(Writer, context, branch: null, PullMode.Rebase, progress: null, Timeout, Token)).StoppedIn.ShouldBe(OperationInProgress.Rebase);
        _local.WriteFile("a.txt", "both\n");
        _local.Git("add", "a.txt");
        await OperationSteps.ContinueAsync(Writer, context, Timeout, Token);

        _local.Git("log", "-1", "--format=%s").ShouldBe("#12 Ours");
    }

    [Fact]
    public async Task PullAsync_ReportsAMergeThatStoppedWithConflicts()
    {
        PushFromOther("a.txt", "theirs\n");
        _local.WriteFile("a.txt", "ours\n");
        _local.Commit("Ours");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        var result = await RemoteService.PullAsync(Writer, context, branch: null, PullMode.Merge, progress: null, Timeout, Token);

        result.StoppedIn.ShouldBe(OperationInProgress.Merge);
        File.Exists(Path.Combine(_local.GitDirectory, "MERGE_HEAD")).ShouldBeTrue();
    }

    [Fact]
    public async Task PullAsync_ReportsAMergeWhoseCommitCannotBeSigned_AndTheNextPullIsRefused()
    {
        PushFromOther("other.txt", "other\n");
        _local.WriteFile("local.txt", "local\n");
        _local.Commit("Local");
        _local.SignWithAMissingProgram();
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        var stopped = await Should.ThrowAsync<OperationStoppedException>(() =>
            RemoteService.PullAsync(Writer, context, branch: null, PullMode.Merge, progress: null, Timeout, Token));
        var refused = await Should.ThrowAsync<OperationInProgressException>(() =>
            RemoteService.PullAsync(Writer, context, branch: null, PullMode.Merge, progress: null, Timeout, Token));

        stopped.Operation.ShouldBe(OperationInProgress.Merge);
        SigningFailure.IsIn(stopped.Output).ShouldBeTrue(stopped.Output);
        refused.Running.ShouldBe(OperationInProgress.Merge);
    }

    [Fact]
    public async Task PullAsync_NeedsABranchWithAnUpstream()
    {
        _local.Git("switch", "--quiet", "--create", "topic");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        var missing = await Should.ThrowAsync<UpstreamMissingException>(() =>
            RemoteService.PullAsync(Writer, context, branch: null, PullMode.Default, progress: null, Timeout, Token));
        missing.Branch.ShouldBe("topic");
        missing.Message.ShouldBe("The branch 'topic' has no upstream. Push it to a remote to give it one.");

        _local.Git("switch", "--quiet", "--detach", "HEAD");
        await Should.ThrowAsync<NoCurrentBranchException>(() =>
            RemoteService.PullAsync(Writer, context, branch: null, PullMode.Default, progress: null, Timeout, Token));
    }

    [Fact]
    public async Task PushAsync_PushesTheBranchToItsUpstream()
    {
        _local.WriteFile("b.txt", "b\n");
        var local = _local.Commit("Local");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);
        var progress = new ProgressLines();

        var result = await RemoteService.PushAsync(Writer, context, branch: null, remote: null, commit: null, forceWithLease: false, progress, Timeout, Token);

        result.ShouldBe(new PushResult("origin", "main", UpToDate: false));
        GitCli.Expect(_upstream, null, "rev-parse", "refs/heads/main").ShouldBe(local);
        progress.Lines.ShouldNotBeEmpty();

        var again = await RemoteService.PushAsync(Writer, context, branch: null, remote: null, commit: null, forceWithLease: false, progress: null, Timeout, Token);

        again.UpToDate.ShouldBeTrue();
    }

    [Fact]
    public async Task PushAsync_ANewBranchNeedsARemoteAndThenTracksIt()
    {
        _local.Git("switch", "--quiet", "--create", "topic");
        _local.WriteFile("b.txt", "b\n");
        var local = _local.Commit("Topic");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        var missing = await Should.ThrowAsync<UpstreamMissingException>(() =>
            RemoteService.PushAsync(Writer, context, branch: null, remote: null, commit: null, forceWithLease: false, progress: null, Timeout, Token));
        missing.Upstream.ShouldBeNull();
        await Should.ThrowAsync<ArgumentException>(() =>
            RemoteService.PushAsync(Writer, context, branch: null, "missing", commit: null, forceWithLease: false, progress: null, Timeout, Token));

        await RemoteService.PushAsync(Writer, context, branch: null, "origin", commit: null, forceWithLease: false, progress: null, Timeout, Token);

        GitCli.Expect(_upstream, null, "rev-parse", "refs/heads/topic").ShouldBe(local);
        _local.Git("rev-parse", "--abbrev-ref", "topic@{upstream}").ShouldBe("origin/topic");
    }

    [Fact]
    public async Task PushAsync_RefusesAnUpstreamWithAnotherName()
    {
        _local.Git("switch", "--quiet", "--create", "feature", "--track", "origin/main");
        _local.WriteFile("b.txt", "b\n");
        _local.Commit("Feature");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        var missing = await Should.ThrowAsync<UpstreamMissingException>(() =>
            RemoteService.PushAsync(Writer, context, branch: null, remote: null, commit: null, forceWithLease: false, progress: null, Timeout, Token));

        missing.Upstream.ShouldBe("origin/main");
        GitCli.Expect(_upstream, null, "rev-parse", "refs/heads/main").ShouldBe(_first);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PushAsync_IsRejectedWhenTheRemoteHasNewCommitsAndForcesOnlyWithAValidLease(bool hasReflog)
    {
        var pushed = PushFromOther("b.txt", "b\n");
        _local.WriteFile("c.txt", "c\n");
        var local = _local.Commit("Local");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        var rejected = await Should.ThrowAsync<PushRejectedException>(() =>
            RemoteService.PushAsync(Writer, context, branch: null, remote: null, commit: null, forceWithLease: false, progress: null, Timeout, Token));
        rejected.Reason.ShouldBe(PushRejection.FetchFirst);
        rejected.Output.ShouldContain("refs/heads/main");
        rejected.Replaced.ShouldBeNull();

        var stale = await Should.ThrowAsync<PushRejectedException>(() =>
            ForceAsync());
        stale.Reason.ShouldBe(PushRejection.StaleInfo);

        await RemoteService.FetchAsync(Writer, context, "origin", progress: null, Timeout, Token);
        var notIntegrated = await Should.ThrowAsync<PushRejectedException>(() =>
            ForceAsync());
        notIntegrated.Reason.ShouldBe(PushRejection.NotIntegrated);

        var nonFastForward = await Should.ThrowAsync<PushRejectedException>(() =>
            RemoteService.PushAsync(Writer, context, branch: null, remote: null, commit: null, forceWithLease: false, progress: null, Timeout, Token));
        nonFastForward.Reason.ShouldBe(PushRejection.NonFastForward);
        var replaced = nonFastForward.Replaced.ShouldNotBeNull();
        (replaced.Count, replaced.IsWholeBranch).ShouldBe((1, false));
        replaced.Latest.ShouldBe([new ListedCommit(pushed, "Alice Example", "Other b.txt")]);

        _local.Git("merge", "--quiet", "--strategy=ours", "--no-edit", "origin/main");
        _local.Git("reset", "--quiet", "--hard", local);

        await ForceAsync();

        GitCli.Expect(_upstream, null, "rev-parse", "refs/heads/main").ShouldBe(local);
        GitCli.Expect(_upstream, null, "cat-file", "-t", pushed).ShouldBe("commit");

        Task<PushResult> ForceAsync()
        {
            if (!hasReflog)
            {
                _local.Git("reflog", "expire", "--expire=now", "--expire-unreachable=now", "refs/remotes/origin/main");
            }

            return RemoteService.PushAsync(Writer, context, branch: null, remote: null, commit: null, forceWithLease: true, progress: null, Timeout, Token);
        }
    }

    /// <summary>The remote is at a commit that the branch got together with a later one, so no entry of its reflog names it.</summary>
    [Theory]
    [InlineData("topic", true)]
    [InlineData("oprava-\u010d\u00e1rky", true)]
    [InlineData("topic", false)]
    public async Task PushAsync_ForcesABranchOnlyWhenItsOwnReflogHasTheRemoteCommit(string branch, bool hasReflog)
    {
        _local.WriteFile("b.txt", "b\n");
        _local.Commit("Pushed");
        _local.WriteFile("c.txt", "c\n");
        var later = _local.Commit("Later");
        _local.Git("config", "core.logAllRefUpdates", hasReflog ? "true" : "false");
        _local.Git("update-ref", "--create-reflog", "refs/remotes/refs/heads/" + branch, later);
        _local.Git("branch", branch);
        _local.Git("push", "--quiet", "origin", "main~1:refs/heads/" + branch);
        _local.Git("branch", "--quiet", "--set-upstream-to", "origin/" + branch, branch);
        _local.Git("switch", "--quiet", branch);
        _local.Git("reset", "--quiet", "--hard", _first);
        _local.WriteFile("d.txt", "d\n");
        var own = _local.Commit("Own");
        if (hasReflog)
        {
            _local.Git("reflog", "expire", "--expire=now", "--expire-unreachable=now", "refs/remotes/origin/" + branch);
        }

        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);
        Task<PushResult> ForceAsync() => RemoteService.PushAsync(Writer, context, branch, remote: null, commit: null, forceWithLease: true, progress: null, Timeout, Token);

        if (hasReflog)
        {
            await ForceAsync();
        }
        else
        {
            (await Should.ThrowAsync<PushRejectedException>(ForceAsync)).Reason.ShouldBe(PushRejection.NotIntegrated);
        }

        (GitCli.Expect(_upstream, null, "rev-parse", "refs/heads/" + branch) == own).ShouldBe(hasReflog);
    }

    [Fact]
    public async Task PushAndPull_LeaveAnotherBranchAloneWhenTheBranchTheUserSawIsNotCheckedOutAnyMore()
    {
        PushFromOther("b.txt", "b\n");
        _local.WriteFile("c.txt", "c\n");
        _local.Commit("Local");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);
        var rejected = await Should.ThrowAsync<PushRejectedException>(() =>
            RemoteService.PushAsync(Writer, context, "main", remote: null, commit: null, forceWithLease: false, progress: null, Timeout, Token));
        rejected.Branch.ShouldBe("main");
        _local.Git("switch", "--quiet", "--create", "topic");
        var topic = _local.Git("rev-parse", "HEAD");

        var push = await Should.ThrowAsync<BranchChangedException>(() =>
            RemoteService.PushAsync(Writer, context, rejected.Branch, "origin", commit: null, forceWithLease: true, progress: null, Timeout, Token));
        await Should.ThrowAsync<BranchChangedException>(() =>
            RemoteService.PullAsync(Writer, context, rejected.Branch, PullMode.Merge, progress: null, Timeout, Token));

        push.Message.ShouldContain("'main'");
        push.Message.ShouldContain("'topic'");
        GitCli.Expect(_upstream, null, "for-each-ref", "--format=%(refname)", "refs/heads/topic").ShouldBeEmpty();
        _local.Git("rev-parse", "HEAD").ShouldBe(topic);
    }

    [Fact]
    public async Task PushAsync_ForcesABranchWithoutAnUpstreamToTheGivenRemoteAndTracksIt()
    {
        _local.Git("switch", "--quiet", "--create", "topic");
        _local.WriteFile("c.txt", "c\n");
        var pushed = _local.Commit("Pushed");
        _local.Git("push", "--quiet", "origin", "topic");
        _local.Git("commit", "--quiet", "--amend", "--message", "Amended");
        var amended = _local.Git("rev-parse", "HEAD").Trim();
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        await Should.ThrowAsync<PushRejectedException>(() =>
            RemoteService.PushAsync(Writer, context, branch: null, "origin", commit: null, forceWithLease: false, progress: null, Timeout, Token));
        await RemoteService.PushAsync(Writer, context, branch: null, "origin", commit: null, forceWithLease: true, progress: null, Timeout, Token);

        amended.ShouldNotBe(pushed);
        GitCli.Expect(_upstream, null, "rev-parse", "refs/heads/topic").ShouldBe(amended);
        _local.Git("rev-parse", "--abbrev-ref", "topic@{upstream}").Trim().ShouldBe("origin/topic");
    }

    [Fact]
    public async Task PushAsync_NamesTheNewestCommitsThatForcingItWouldDelete()
    {
        for (var number = 1; number <= 12; number++)
        {
            _local.WriteFile("c.txt", $"{number}\n");
            _local.Commit($"Change {number}");
        }

        _local.Git("push", "--quiet");
        _local.Git("reset", "--quiet", "--hard", _first);
        _local.WriteFile("d.txt", "d\n");
        _local.Commit("Instead");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        var rejected = await Should.ThrowAsync<PushRejectedException>(() =>
            RemoteService.PushAsync(Writer, context, branch: null, remote: null, commit: null, forceWithLease: false, progress: null, Timeout, Token));

        var replaced = rejected.Replaced.ShouldNotBeNull();
        (replaced.Count, replaced.IsWholeBranch).ShouldBe((12, false));
        replaced.Latest.Select(commit => commit.Subject).ShouldBe(Enumerable.Range(3, 10).Reverse().Select(number => $"Change {number}"));
    }

    [Theory]
    [InlineData("+refs/heads/*:refs/remotes/origin/*", "refs/remotes/origin/work/new")]
    [InlineData("refs/heads/work/new:refs/remotes/here/new", "refs/remotes/here/new")]
    [InlineData("+refs/heads/work/*:refs/remotes/work/*", "refs/remotes/work/new")]
    [InlineData("+refs/heads/*/new:refs/remotes/new/*", "refs/remotes/new/work")]
    [InlineData("+refs/heads/main:refs/remotes/origin/main", null)]
    [InlineData("refs/heads/work/new", null)]
    public async Task PushAsync_LooksForTheRemoteBranchWhereAFetchPutsIt(string refspec, string? tracking)
    {
        _local.Git("config", "remote.origin.fetch", refspec);
        _local.Git("switch", "--quiet", "--create", "work/new");
        _local.WriteFile("c.txt", "c\n");
        var pushed = _local.Commit("Pushed");
        _local.Git("push", "--quiet", "origin", "work/new");
        _local.TryGit("rev-parse", "--verify", "--quiet", tracking ?? "refs/remotes/origin/work/new").StandardOutput.Trim().ShouldBe(tracking is null ? "" : pushed);
        _local.Git("commit", "--quiet", "--amend", "--message", "Amended");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        var rejected = await Should.ThrowAsync<PushRejectedException>(() =>
            RemoteService.PushAsync(Writer, context, branch: null, "origin", commit: null, forceWithLease: false, progress: null, Timeout, Token));

        rejected.Reason.ShouldBe(PushRejection.NonFastForward);
        rejected.Replaced?.Latest.ShouldHaveSingleItem().Id.ShouldBe(pushed);
        (rejected.Replaced is null).ShouldBe(tracking is null);
    }

    [Fact]
    public async Task PushAsync_ReportsWhenTheRemoteItselfRefuses()
    {
        var hook = Path.Combine(_upstream, "hooks", "pre-receive");
        File.WriteAllText(hook, "#!/bin/sh\necho 'main is protected' >&2\nexit 1\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(hook, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        _local.WriteFile("b.txt", "b\n");
        _local.Commit("Local");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        var rejected = await Should.ThrowAsync<PushRejectedException>(() =>
            RemoteService.PushAsync(Writer, context, branch: null, remote: null, commit: null, forceWithLease: false, progress: null, Timeout, Token));

        rejected.Reason.ShouldBe(PushRejection.RemoteRejected);
        rejected.Output.ShouldContain("main is protected");
    }

    [Fact]
    public async Task FetchAsync_ReportsARemoteThatNeedsCredentials()
    {
        using var server = new AuthenticatingServer();
        _local.Git("remote", "add", "private", server.Url);
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        var failed = await Should.ThrowAsync<RemoteAuthenticationFailedException>(() =>
            RemoteService.FetchAsync(Writer, context, "private", progress: null, Timeout, Token));

        failed.IsHostKeyUnknown.ShouldBeFalse();
        failed.Output.ShouldContain("terminal prompts disabled");
    }

    [Fact]
    public async Task FetchAsync_TellsAnUnknownServerFromRefusedCredentials()
    {
        _local.Git("remote", "add", "server", "ssh://git@server.example/project.git");
        _local.Git("config", "core.sshCommand", "f() { echo 'Host key verification failed.' >&2; exit 255; }; f");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        var failed = await Should.ThrowAsync<RemoteAuthenticationFailedException>(() =>
            RemoteService.FetchAsync(Writer, context, "server", progress: null, Timeout, Token));

        failed.IsHostKeyUnknown.ShouldBeTrue();
        failed.Message.ShouldContain("host key");
    }

    [Theory]
    [InlineData("http://127.0.0.1:1/project.git", true)]
    [InlineData("git://127.0.0.1:1/project.git", true)]
    [InlineData("http://server.invalid/project.git", true)]
    [InlineData("no-such-directory", false)]
    public async Task FetchAsync_SaysWhetherTheRemoteWasReached(string url, bool unreachable)
    {
        _local.Git("remote", "add", "server", url);
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        var refused = await Should.ThrowAsync<GitRefusedException>(() =>
            RemoteService.FetchAsync(Writer, context, "server", progress: null, Timeout, Token));

        RemoteConnection.HasFailed(refused.Output).ShouldBe(unreachable, refused.Output);
    }

    [Fact]
    public async Task PushAsync_DoesNotTakeAConnectionOfAHookForTheRemotes()
    {
        _local.WriteFile("local.txt", "local\n");
        _local.Commit("Local");
        _local.WriteHook("pre-push", "#!/bin/sh\necho 'connect to database: Connection refused' >&2\nexit 1\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        var refused = await Should.ThrowAsync<GitRefusedException>(() =>
            RemoteService.PushAsync(Writer, context, branch: null, remote: null, commit: null, forceWithLease: false, progress: null, Timeout, Token));

        refused.Output.ShouldContain("Connection refused");
        RemoteConnection.HasFailed(refused.Output).ShouldBeFalse();
    }

    [Fact]
    public async Task PullAsync_ReportsARemoteThatNeedsCredentials()
    {
        using var server = new AuthenticatingServer();
        _local.Git("remote", "set-url", "origin", server.Url);
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        var failed = await Should.ThrowAsync<RemoteAuthenticationFailedException>(() =>
            RemoteService.PullAsync(Writer, context, branch: null, PullMode.Default, progress: null, Timeout, Token));

        failed.Output.ShouldContain("terminal prompts disabled");
    }

    /// <summary>An HTTP server that answers every request with 401 and a Basic challenge.</summary>
    private sealed class AuthenticatingServer : IDisposable
    {
        private static readonly byte[] Unauthorized = Encoding.ASCII.GetBytes(
            "HTTP/1.1 401 Unauthorized\r\nWWW-Authenticate: Basic realm=\"repository\"\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");

        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;

        public AuthenticatingServer()
        {
            _listener.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/repo.git";
            _loop = ServeAsync(_stop.Token);
        }

        public string Url { get; }

        public void Dispose()
        {
            _stop.Cancel();
            _loop.GetAwaiter().GetResult();
            _listener.Dispose();
            _stop.Dispose();
        }

        private async Task ServeAsync(CancellationToken cancellationToken)
        {
            try
            {
                while (true)
                {
                    using var client = await _listener.AcceptTcpClientAsync(cancellationToken);
                    using var reader = new StreamReader(client.GetStream(), Encoding.ASCII);
                    while (await reader.ReadLineAsync(cancellationToken) is { Length: > 0 })
                    {
                    }

                    await client.GetStream().WriteAsync(Unauthorized, cancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    [Theory]
    [InlineData(PullMode.Default, null)]
    [InlineData(PullMode.Default, "true")]
    [InlineData(PullMode.Merge, null)]
    [InlineData(PullMode.Rebase, null)]
    public async Task PullAsync_WhenAnIgnoredFileWouldBeOverwritten_IsRefusedAfterTheFetch(PullMode mode, string? rebases)
    {
        if (rebases is not null)
        {
            _local.Git("config", "pull.rebase", rebases);
        }

        _local.WriteFile(".git/info/exclude", ".env\n").WriteFile(".env", "mine\n");
        var pushed = PushFromOther(".env", "other\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        var refused = await Should.ThrowAsync<FilesInTheWayException>(() =>
            RemoteService.PullAsync(Writer, context, branch: null, mode, progress: null, Timeout, Token));

        refused.Paths.ShouldBe([".env"]);
        File.ReadAllText(_local.FullPath(".env")).ShouldBe("mine\n");
        _local.Git("rev-parse", "HEAD").ShouldBe(_first);
        _local.Git("rev-parse", "origin/main").ShouldBe(pushed);
    }

    [Theory]
    [InlineData("merge.autoStash", null)]
    [InlineData("pull.autoStash", "merge.autoStash")]
    public async Task PullAsync_ThatMerges_KeepsChangesOfAFileMarkedAsUnchanged(string stashes, string? doesNot)
    {
        PushFromOther("shared.txt", "other\n");
        var head = _local.WriteFile("settings.txt", "settings\n").WriteFile("shared.txt", "local\n").Commit("Local");
        _local.Git("config", stashes, "true");
        if (doesNot is not null)
        {
            _local.Git("config", doesNot, "false");
        }

        _local.Git("update-index", "--assume-unchanged", "settings.txt");
        _local.WriteFile("settings.txt", "mine\n").WriteFile("shared.txt", "changed\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        Task PullAsync(PullMode mode) => RemoteService.PullAsync(Writer, context, branch: null, mode, progress: null, Timeout, Token);
        await Should.ThrowAsync<PullNotFastForwardException>(() => PullAsync(PullMode.Default));
        if (stashes == "pull.autoStash" && InstalledGit.Version < new GitVersion(2, 51, 0))
        {
            (await Should.ThrowAsync<LocalChangesInTheWayException>(() => PullAsync(PullMode.Merge))).Paths.ShouldBe(["shared.txt"]);
        }
        else
        {
            (await Should.ThrowAsync<MarkedFilesChangedException>(() => PullAsync(PullMode.Merge))).Paths.ShouldBe(["settings.txt"]);
        }

        File.ReadAllText(_local.FullPath("settings.txt")).ShouldBe("mine\n");
        File.ReadAllText(_local.FullPath("shared.txt")).ShouldBe("changed\n");
        _local.Git("rev-parse", "HEAD").ShouldBe(head);
    }

    [Fact]
    public async Task PullAsync_ThatDoesNotStash_IsRefusedForLocalChangesInTheWay()
    {
        Assert.SkipWhen(InstalledGit.Version < new GitVersion(2, 51, 0), "Older git has no setting of its own for pull.");
        PushFromOther("a.txt", "other\n");
        _local.WriteFile("local.txt", "local\n").Commit("Local");
        _local.Git("config", "merge.autoStash", "true");
        _local.Git("config", "pull.autoStash", "false");
        _local.WriteFile("a.txt", "changed\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        (await Should.ThrowAsync<LocalChangesInTheWayException>(() =>
            RemoteService.PullAsync(Writer, context, branch: null, PullMode.Merge, progress: null, Timeout, Token))).Paths.ShouldBe(["a.txt"]);

        File.ReadAllText(_local.FullPath("a.txt")).ShouldBe("changed\n");
    }

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    public async Task PullAsync_WithNothingNew_LeavesAFileAloneThatIsNotTrackedAnyMore(string rebases)
    {
        _local.Git("config", "pull.rebase", rebases);
        _local.WriteFile(".env", "old\n").Commit("Settings");
        _local.Git("push", "--quiet", "origin", "main");
        _local.Git("rm", "--quiet", "--cached", ".env");
        var commit = _local.WriteFile(".gitignore", ".env\n").Commit("Stop tracking the settings");
        _local.WriteFile(".env", "mine\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        await RemoteService.PullAsync(Writer, context, branch: null, PullMode.Default, progress: null, Timeout, Token);

        _local.Git("rev-parse", "HEAD").ShouldBe(commit);
        File.ReadAllText(_local.FullPath(".env")).ShouldBe("mine\n");
    }

    [Theory]
    [InlineData(PullMode.Default)]
    [InlineData(PullMode.Merge)]
    [InlineData(PullMode.Rebase)]
    public async Task PullAsync_CancelledWhileItWritesFiles_RunsToItsEnd(PullMode mode)
    {
        _other.WriteFile(".gitattributes", "*.dat filter=slow\n").WriteFile("slow.dat", "slow\n").WriteFile("z.txt", "z\n");
        var pushed = _other.Commit("Slow file");
        _other.Git("push", "--quiet", "origin", "main");
        if (mode != PullMode.Default)
        {
            _local.WriteFile("local.txt", "local\n").Commit("Local");
        }

        SlowFilter.Define(_local, "sleep 1");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var pull = RemoteService.PullAsync(Writer, context, branch: null, mode, progress: null, Timeout, cancel.Token);
        await SlowFilter.StartedAsync(_local, Token);
        await cancel.CancelAsync();
        (await pull).StoppedIn.ShouldBeNull();

        File.ReadAllText(_local.FullPath("z.txt")).ShouldBe("z\n");
        _local.Git("merge-base", "HEAD", pushed).ShouldBe(pushed);
        _local.Git("status", "--porcelain").ShouldBeEmpty();
        File.Exists(_local.FullPath(".git/index.lock")).ShouldBeFalse();
    }

    [Fact]
    public async Task PullAsync_CancelledBeforeItWritesFiles_ChangesNoBranch()
    {
        var pushed = PushFromOther("other.txt", "other\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var progress = new CancellingProgress(cancel);

        await Should.ThrowAsync<OperationCanceledException>(() =>
            RemoteService.PullAsync(Writer, context, branch: null, PullMode.Default, progress, Timeout, cancel.Token));

        progress.IsWriting.ShouldBeFalse();
        _local.Git("rev-parse", "HEAD").ShouldBe(_first);
        _local.Git("status", "--porcelain").ShouldBeEmpty();

        await RemoteService.PullAsync(Writer, context, branch: null, PullMode.Default, progress, Timeout, Token);

        progress.IsWriting.ShouldBeTrue();
        _local.Git("rev-parse", "HEAD").ShouldBe(pushed);
    }

    [Theory]
    [InlineData(PullMode.Default)]
    [InlineData(PullMode.Merge)]
    [InlineData(PullMode.Rebase)]
    public async Task PullAsync_ConnectsOnce_AndTakesOnlyTheCommitsItHasChecked(PullMode mode)
    {
        _local.WriteFile(".git/info/exclude", ".env\n").WriteFile(".env", "mine\n");
        if (mode != PullMode.Default)
        {
            _local.WriteFile("local.txt", "local\n").Commit("Local");
        }

        var pushed = PushFromOther("b.txt", "b\n");
        var progress = new CallingProgress(() => PushFromOther(".env", "other\n"));
        using var runner = new ObservedGitRunner(Runners.Create());
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        await RemoteService.PullAsync(Writers.CreateTrusting(runner: runner), context, branch: null, mode, progress, Timeout, Token);

        _local.Git("merge-base", "HEAD", pushed).ShouldBe(pushed);
        _local.TryGit("cat-file", "-e", _other.Git("rev-parse", "HEAD")).ExitCode.ShouldNotBe(0);
        File.ReadAllText(_local.FullPath(".env")).ShouldBe("mine\n");
        File.ReadAllText(_local.FullPath("b.txt")).ShouldBe("b\n");
        runner.Requests.Count(request => request.Subcommand is "fetch" or "pull" or "ls-remote").ShouldBe(1);
    }

    [Theory]
    [InlineData("fetch", PullMode.Default)]
    [InlineData("fetch", PullMode.Rebase)]
    [InlineData("merge-base", PullMode.Default)]
    [InlineData("merge-base", PullMode.Rebase)]
    public async Task PullAsync_WhenAnotherProgramSwitchesTheBranchMeanwhile_LeavesTheOtherBranchAlone(string during, PullMode mode)
    {
        _local.Git("branch", "topic");
        PushFromOther("b.txt", "b\n");
        using var runner = new ObservedGitRunner(Runners.Create())
        {
            Meanwhile = request =>
            {
                if (request.Subcommand == during)
                {
                    _local.Git("switch", "--quiet", "topic");
                }
            },
        };
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        var changed = await Should.ThrowAsync<BranchChangedException>(() =>
            RemoteService.PullAsync(Writers.CreateTrusting(runner: runner), context, branch: null, mode, progress: null, Timeout, Token));

        changed.Message.ShouldBe("Nothing was done: it was meant for the branch 'main', but 'topic' is checked out now.");
        _local.Git("rev-parse", "topic").ShouldBe(_first);
        _local.Git("rev-parse", "main").ShouldBe(_first);
        _local.Git("status", "--porcelain").ShouldBeEmpty();
    }

    [Fact]
    public async Task PullAsync_WhenAnotherProgramFetchesMeanwhile_TakesNothingThatItHasNotChecked()
    {
        PushFromOther("b.txt", "b\n");
        var fetches = 0;
        using var runner = new ObservedGitRunner(Runners.Create())
        {
            Meanwhile = request =>
            {
                if (request.Subcommand == "merge-base" && fetches++ == 0)
                {
                    PushFromOther("c.txt", "c\n");
                    _local.Git("fetch", "--quiet");
                }
            },
        };
        var writer = Writers.CreateTrusting(runner: runner);
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        var refused = await Should.ThrowAsync<GitRefusedException>(() =>
            RemoteService.PullAsync(writer, context, branch: null, PullMode.Default, progress: null, Timeout, Token));

        refused.Output.ShouldBe("Nothing was merged: another program fetched into this repository meanwhile. Pull again.");
        _local.Git("rev-parse", "HEAD").ShouldBe(_first);

        await RemoteService.PullAsync(writer, context, branch: null, PullMode.Default, progress: null, Timeout, Token);

        _local.Git("rev-parse", "HEAD").ShouldBe(_other.Git("rev-parse", "HEAD"));
    }

    [Fact]
    public async Task PullAsync_WhenAnotherProgramStartsAMergeMeanwhile_LeavesTheMergeAlone()
    {
        _local.Git("switch", "--quiet", "--create", "topic");
        var topic = _local.WriteFile("topic.txt", "topic\n").Commit("Topic");
        _local.Git("switch", "--quiet", "main");
        PushFromOther("b.txt", "b\n");
        using var runner = new ObservedGitRunner(Runners.Create())
        {
            Meanwhile = request =>
            {
                if (request.Subcommand == "fetch")
                {
                    _local.Git("merge", "--quiet", "--no-ff", "--no-commit", "topic");
                }
            },
        };
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        (await Should.ThrowAsync<OperationInProgressException>(() =>
            RemoteService.PullAsync(Writers.CreateTrusting(runner: runner), context, branch: null, PullMode.Merge, progress: null, Timeout, Token)))
            .Running.ShouldBe(OperationInProgress.Merge);

        _local.Git("rev-parse", "MERGE_HEAD").ShouldBe(topic);
        _local.Git("status", "--porcelain").ShouldBe("A  topic.txt");
    }

    [Fact]
    public async Task PullAsync_ThatRebases_DoesNotBringBackCommitsThatTheRemoteHasDropped()
    {
        PushFromOther("dropped.txt", "dropped\n");
        _local.Git("pull", "--quiet", "--ff-only");
        _local.WriteFile("local.txt", "local\n").Commit("Local");
        _other.Git("reset", "--quiet", "--hard", _first);
        _other.WriteFile("b.txt", "b\n");
        var pushed = _other.Commit("Instead");
        _other.Git("push", "--quiet", "--force", "origin", "main");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        await RemoteService.PullAsync(Writer, context, branch: null, PullMode.Rebase, progress: null, Timeout, Token);

        _local.Git("rev-parse", "HEAD~1").ShouldBe(pushed);
        _local.Git("log", "-1", "--format=%s").ShouldBe("Local");
        File.Exists(_local.FullPath("dropped.txt")).ShouldBeFalse();
    }

    [Theory]
    [InlineData("pull.rebase", "merges", 1, "Local")]
    [InlineData("pull.rebase", "true", 0, "Local|Topic")]
    [InlineData("pull.rebase", "interactive", 0, "Local|Topic")]
    [InlineData("pull.rebase", "false", 2, "Merge branch 'main' of <upstream>")]
    [InlineData("branch.main.rebase", "merges", 1, "Local")]
    [InlineData("pull.ff", "true", 2, "Merge branch 'main' of <upstream>")]
    public async Task PullAsync_CombinesTheCommitsAsTheSettingsSay(string setting, string value, int merges, string subjects)
    {
        _local.Git("switch", "--quiet", "--create", "topic");
        _local.WriteFile("topic.txt", "topic\n").Commit("Topic");
        _local.Git("switch", "--quiet", "main");
        _local.WriteFile("local.txt", "local\n").Commit("Local");
        _local.Git("merge", "--quiet", "--no-edit", "topic");
        if (setting.StartsWith("branch.", StringComparison.Ordinal))
        {
            _local.Git("config", "pull.rebase", "false");
        }

        _local.Git("config", setting, value);
        var pushed = PushFromOther("b.txt", "b\n");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        (await RemoteService.PullAsync(Writer, context, branch: null, PullMode.Default, progress: null, Timeout, Token)).StoppedIn.ShouldBeNull();

        _local.Git("merge-base", "HEAD", pushed).ShouldBe(pushed);
        _local.Git("rev-list", "--merges", "--count", "HEAD").ShouldBe(merges.ToString(CultureInfo.InvariantCulture));
        var tip = _local.Git("log", "--format=%s", "-1").Replace(_upstream, "<upstream>", StringComparison.Ordinal);
        (merges == 1 ? "Merge branch 'topic'" : subjects).ShouldContain(tip);
        _local.Git("reflog", "-1", "--format=%gs").ShouldStartWith("pull");
    }

    [Fact]
    public async Task PullAsync_WithoutFastForwards_MakesAMergeCommit()
    {
        var pushed = PushFromOther("b.txt", "b\n");
        _local.Git("config", "pull.ff", "false");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        await RemoteService.PullAsync(Writer, context, branch: null, PullMode.Default, progress: null, Timeout, Token);

        _local.Git("rev-parse", "HEAD^1").ShouldBe(_first);
        _local.Git("rev-parse", "HEAD^2").ShouldBe(pushed);
    }

    [Theory]
    [InlineData("pull.rebase", "sometimes")]
    [InlineData("branch.main.rebase", "preserve")]
    [InlineData("pull.ff", "never")]
    public async Task PullAsync_WithASettingThatGitDoesNotKnow_IsRefusedBeforeTheFetch(string setting, string value)
    {
        PushFromOther("b.txt", "b\n");
        _local.Git("config", setting, value);
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        var refused = await Should.ThrowAsync<GitRefusedException>(() =>
            RemoteService.PullAsync(Writer, context, branch: null, PullMode.Default, progress: null, Timeout, Token));

        refused.Output.ShouldBe($"Nothing was done: the setting '{setting}' has the value '{value}', which is not supported.");
        _local.Git("rev-parse", "HEAD").ShouldBe(_first);
        _local.Git("rev-parse", "origin/main").ShouldBe(_first);
    }

    [Fact]
    public async Task PullAsync_WhenTheRemoteBranchIsGone_SaysSo()
    {
        _other.Git("push", "--quiet", "origin", "main:kept");
        GitCli.Expect(_upstream, null, "symbolic-ref", "HEAD", "refs/heads/kept");
        _other.Git("push", "--quiet", "origin", "--delete", "main");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        var refused = await Should.ThrowAsync<GitRefusedException>(() =>
            RemoteService.PullAsync(Writer, context, branch: null, PullMode.Default, progress: null, Timeout, Token));

        refused.Output.ShouldBe("The remote does not have the upstream branch any more. Nothing was merged.");
        _local.Git("rev-parse", "HEAD").ShouldBe(_first);
    }

    [Theory]
    [InlineData("only")]
    [InlineData("true")]
    public async Task PullAsync_ThatFastForwards_LeavesStagedChangesOfOtherFilesAlone(string setting)
    {
        var pushed = PushFromOther("b.txt", "b\n");
        _local.Git("config", "pull.ff", setting);
        _local.Git("config", "merge.ff", "false");
        _local.WriteFile("a.txt", "mine\n");
        _local.Git("add", "a.txt");
        await using var context = await Infrastructure.Repositories.OpenAsync(_local.Path);

        await RemoteService.PullAsync(Writer, context, branch: null, PullMode.Default, progress: null, Timeout, Token);

        _local.Git("rev-parse", "HEAD").ShouldBe(pushed);
        _local.Git("status", "--porcelain").ShouldBe("M  a.txt");
        File.ReadAllText(_local.FullPath("a.txt")).ShouldBe("mine\n");
    }

    /// <summary>Cancels at the first line of the fetch.</summary>
    private sealed class CancellingProgress(CancellationTokenSource cancel) : IPullProgress
    {
        public bool IsWriting { get; private set; }

        public void Report(string value) => cancel.Cancel();

        public void StartWriting() => IsWriting = true;
    }

    /// <summary>Calls something right before the pull changes files.</summary>
    private sealed class CallingProgress(Action writing) : IPullProgress
    {
        public void Report(string value)
        {
        }

        public void StartWriting() => writing();
    }
}
