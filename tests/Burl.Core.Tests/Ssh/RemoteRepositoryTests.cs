using System.Text;
using System.Threading.Channels;
using Burl.Core.Content;
using Burl.Core.Files;
using Burl.Core.Git;
using Burl.Core.History;
using Burl.Core.Repositories;
using Burl.Core.Ssh;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Trust;
using Burl.Core.Watching;
using Burl.Core.Writing;
using Burl.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Burl.Core.Tests.Ssh;

/// <summary>
/// Repositories on a server, opened through the stand-in for the OpenSSH client (tests/Burl.FakeSsh), which runs the
/// remote commands with a local sh. The server is a POSIX system; Git for Windows reports Windows paths, so these tests
/// run outside Windows.
/// </summary>
public sealed class RemoteRepositoryTests : IAsyncDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly IRepositoryTrustStore _store = Substitute.For<IRepositoryTrustStore>();
    private readonly List<RepositoryContext> _opened = [];
    private readonly ServerOutage _outage = new();
    private readonly DirectoryInfo _scratch = Directory.CreateTempSubdirectory("burl-remote-test-");

    public RemoteRepositoryTests()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The stand-in server needs a POSIX git.");
        _repository.WriteFile("a.txt", "one\n").WriteFile("src/b.txt", "two\n");
        _repository.Commit("Initial");
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var context in _opened)
        {
            await context.DisposeAsync();
        }

        _outage.Dispose();
        _repository.Dispose();
        TestDirectory.Delete(_scratch.FullName);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Url => "ssh://alice@server.test" + _repository.Path;

    [Fact]
    public async Task OpenAsync_OpensTheRepositoryOnTheServerUnderItsUrl()
    {
        var repository = await OpenAsync($"alice@server.test:{_repository.Path}/src");

        repository.IsRemote.ShouldBeTrue();
        repository.Remote.ShouldBe(new SshDestination("alice", "server.test", null));
        repository.WorkingTree.ShouldBe(_repository.Path);
        repository.Location.ShouldBe(Url);
        repository.Files.ShouldBeOfType<SshRepositoryFiles>();
    }

    [Theory]
    [InlineData("")]
    [InlineData("/src")]
    public async Task OpenAsync_FindsALinkedWorktreeAndItsConfig(string directory)
    {
        var worktree = Path.Combine(_scratch.FullName, "linked");
        _repository.Git("worktree", "add", "--quiet", "-b", "linked", worktree);

        var repository = await OpenAsync("server.test:" + worktree + directory);

        repository.WorkingTree.ShouldBe(worktree);
        repository.GitDirectory.ShouldBe(_repository.Path + "/.git/worktrees/linked");
        repository.CommonDirectory.ShouldBe(_repository.Path + "/.git");
        (await repository.IsCurrentAsync(Token)).ShouldBeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("/objects/pack")]
    public async Task OpenAsync_OpensABareRepository(string directory)
    {
        var bare = Path.Combine(_scratch.FullName, "bare.git");
        _repository.Git("clone", "--quiet", "--bare", ".", bare);

        var repository = await OpenAsync("server.test:" + bare + directory);

        repository.WorkingTree.ShouldBeNull();
        repository.GitDirectory.ShouldBe(bare);
        repository.CommonDirectory.ShouldBe(bare);
        (await repository.IsCurrentAsync(Token)).ShouldBeTrue();
    }

    [Fact]
    public async Task OpenAsync_InADirectoryOfTheWorkingTreeFindsTheSameRepository()
    {
        var repository = await OpenAsync(Url + "/src");

        repository.WorkingTree.ShouldBe(_repository.Path);
        repository.CommonDirectory.ShouldBe(_repository.Path + "/.git");
        (await repository.IsCurrentAsync(Token)).ShouldBeTrue();
    }

    [Fact]
    public async Task DiffAlgorithm_FollowsTheConfigOnTheServer()
    {
        await using var registry = new RepositoryRegistry(Infrastructure.Repositories.CreateOpener(_store));
        var opened = await registry.OpenAsync(Url, Token);
        opened.Context.DiffAlgorithm.ShouldBe("histogram");

        _repository.Git("config", "diff.algorithm", "patience");

        (await registry.GetCurrentAsync(opened.Id, Token)).DiffAlgorithm.ShouldBe("patience");
    }

    [Fact]
    public async Task Log_DoesNotTakeASlowLineForAMissingCommitGraph()
    {
        var repository = await OpenAsync(Url);

        var page = await HistoryService.GetLogAsync(repository, new LogQuery { AllRefs = true }, new HistoryOptions { SlowFirstPage = TimeSpan.Zero }, new HistoryCache(), Token);

        page.Commits.Select(commit => commit.Subject).ShouldBe(["Initial"]);
        page.SuggestCommitGraph.ShouldBeFalse();
    }

    [Fact]
    public async Task Status_IsTheSameAsLocally()
    {
        _repository.WriteFile("a.txt", "changed\n").WriteFile("new.txt", "new\n");
        var remote = await OpenAsync(Url);
        var local = await Infrastructure.Repositories.OpenAsync(_repository.Path);
        _opened.Add(local);

        var remoteStatus = await StatusService.GetStatusAsync(remote, Token);
        var localStatus = await StatusService.GetStatusAsync(local, Token);

        remoteStatus.ShouldBeEquivalentTo(localStatus);
    }

    [Fact]
    public async Task OpenAsync_KeepsTheTrustDecisionUnderTheUrl()
    {
        using var marker = new MarkerCommand();
        _repository.Git("config", "core.fsmonitor", marker.ShellCommand);
        _store.IsTrustedAsync(Url, Arg.Any<CancellationToken>()).Returns(true);

        var repository = await OpenAsync(Url);

        repository.Trust.IsRestricted.ShouldBeFalse();
        await _store.Received().IsTrustedAsync(Url, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task OpenAsync_ReportsADirectoryThatIsNoRepository()
    {
        await Should.ThrowAsync<NotARepositoryException>(() => OpenAsync("server.test:" + _scratch.FullName));
    }

    [Fact]
    public async Task OpenAsync_ReportsAServerThatRefusesTheKey()
    {
        var exception = await Should.ThrowAsync<SshConnectionException>(() => OpenAsync("denied.example:" + _repository.Path));

        exception.Failure.ShouldBe(SshFailure.Authentication);
    }

    [Fact]
    public async Task ReadOperations_NeverRunRepositoryCommandsWhileUntrusted()
    {
        using var marker = new MarkerCommand();
        _repository.Git("config", "core.fsmonitor", marker.ShellCommand);
        _repository.WriteFile("a.txt", "changed\n");
        var repository = await OpenAsync(Url);

        await StatusService.GetStatusAsync(repository, Token);

        repository.Trust.IsRestricted.ShouldBeTrue();
        marker.Log.ShouldBeEmpty();
    }

    [Fact]
    public async Task Writes_AreRefused()
    {
        var repository = await OpenAsync(Url);
        var writer = Writers.Create(_store);

        await Should.ThrowAsync<RemoteRepositoryReadOnlyException>(() =>
            writer.RunAsync(repository, (_, _) => Task.CompletedTask, Token));
    }

    [Fact]
    public async Task FileContent_IsReadFromTheServer()
    {
        _repository.WriteFile("a.txt", "working ž\n");
        var repository = await OpenAsync(Url);
        var reader = new FileContentReader(Options.Create(new ContentOptions()), Options.Create(new GitOptions()));

        var working = await reader.ReadAsync(repository, FileSide.WorkingTree, "a.txt", full: false, encoding: null, Token);
        var committed = await reader.ReadAsync(repository, FileSide.Parse("HEAD"), "a.txt", full: false, encoding: null, Token);
        var missing = await reader.ReadAsync(repository, FileSide.WorkingTree, "gone.txt", full: false, encoding: null, Token);

        working.Text.ShouldBe("working ž\n");
        committed.Text.ShouldBe("one\n");
        missing.Kind.ShouldBe(ContentKind.Missing);
    }

    [Fact]
    public async Task Files_ReadTheWorkingTreeWithoutLeavingIt()
    {
        File.WriteAllText(Path.Combine(_scratch.FullName, "secret.txt"), "secret\n");
        File.CreateSymbolicLink(_repository.FullPath("link.txt"), "a.txt");
        Directory.CreateSymbolicLink(_repository.FullPath("out"), _scratch.FullName);
        Directory.CreateSymbolicLink(_repository.FullPath("docs"), ".git");
        Directory.CreateDirectory(_repository.FullPath("dir"));
        var files = (await OpenAsync(Url)).Files;

        var file = await files.ReadWorkingTreeAsync(_repository.Path, "a.txt", 1024, Token);
        var tooLarge = await files.ReadWorkingTreeAsync(_repository.Path, "a.txt", 2, Token);
        var link = await files.ReadWorkingTreeAsync(_repository.Path, "link.txt", 1024, Token);
        var directory = await files.ReadWorkingTreeAsync(_repository.Path, "dir", 1024, Token);
        var missing = await files.ReadWorkingTreeAsync(_repository.Path, "none/x.txt", 1024, Token);

        file.ShouldBe(new WorkingTreeEntry(WorkingTreeEntryKind.File, 4, file.Content));
        Encoding.UTF8.GetString(file.Content!).ShouldBe("one\n");
        tooLarge.ShouldBe(new WorkingTreeEntry(WorkingTreeEntryKind.TooLarge, 4, null));
        link.Kind.ShouldBe(WorkingTreeEntryKind.SymbolicLink);
        Encoding.UTF8.GetString(link.Content!).ShouldBe("a.txt");
        directory.Kind.ShouldBe(WorkingTreeEntryKind.Missing);
        missing.Kind.ShouldBe(WorkingTreeEntryKind.Missing);
        await Should.ThrowAsync<InvalidRepositoryPathException>(() => files.ReadWorkingTreeAsync(_repository.Path, "out/secret.txt", 1024, Token));
        await Should.ThrowAsync<InvalidRepositoryPathException>(() => files.ReadWorkingTreeAsync(_repository.Path, "docs/config", 1024, Token));
        await Should.ThrowAsync<InvalidRepositoryPathException>(() => files.ReadWorkingTreeAsync(_repository.Path, "docs/hooks/pre-commit", 1024, Token));
    }

    [Fact]
    public async Task Files_ListExistingPathsAndReadStoredFiles()
    {
        var repository = await OpenAsync(Url);
        var files = repository.Files;
        var message = files.Combine(repository.GitDirectory, "MERGE_MSG");
        await File.WriteAllTextAsync(message, "Message\n", Token);
        var odd = files.Combine(repository.GitDirectory, "it's $HOME `id`");

        var existing = await files.ExistingAsync([message, odd], Token);
        var stored = await files.ReadAsync(message, 1024, Token);
        var absent = await files.ReadAsync(odd, 1024, Token);

        existing.ShouldBe([message]);
        Encoding.UTF8.GetString(stored.Content!).ShouldBe("Message\n");
        absent.ShouldBe(StoredFile.Missing);
    }

    [Fact]
    public async Task DetectOperation_SeesAMergeOnTheServer()
    {
        _repository.Git("switch", "--quiet", "-c", "side");
        _repository.WriteFile("a.txt", "side\n").Commit("Side");
        _repository.Git("switch", "--quiet", "main");
        _repository.WriteFile("a.txt", "main\n").Commit("Main");
        _repository.TryGit("merge", "side");
        var repository = await OpenAsync(Url);

        (await StatusService.DetectOperationAsync(repository, Token)).ShouldBe(OperationInProgress.Merge);
    }

    [Fact]
    public async Task Watchers_PollTheServerForChanges()
    {
        var registry = new RepositoryRegistry(Infrastructure.Repositories.CreateOpener(_store));
        await using var _ = registry;
        await using var watchers = new RepositoryWatchers(
            registry,
            new SystemDirectoryWatching(),
            Options.Create(new WatcherOptions { PollInterval = TimeSpan.FromMilliseconds(50) }),
            TimeProvider.System,
            NullLoggerFactory.Instance);
        var repoId = (await registry.OpenAsync(Url, Token)).Id;
        await using var subscription = watchers.Subscribe(repoId);
        await subscription.Watching;

        _repository.WriteFile("a.txt", "changed\n");
        (await NextAsync(subscription.Events)).ShouldBe(RepositoryChanges.Status);

        _repository.Git("switch", "--quiet", "-c", "feature");
        (await NextAsync(subscription.Events)).ShouldBe(RepositoryChanges.All);

        _repository.Git("switch", "--quiet", "main");
        (await NextAsync(subscription.Events)).ShouldBe(RepositoryChanges.All);

        _repository.Git("tag", "v1");
        (await NextAsync(subscription.Events)).ShouldBe(RepositoryChanges.Refs);
    }

    [Fact]
    public async Task Watchers_OpenTheRepositoryAgainWhenItsConfigChanges()
    {
        await using var registry = new RepositoryRegistry(Infrastructure.Repositories.CreateOpener(_store));
        await using var watchers = new RepositoryWatchers(
            registry,
            new SystemDirectoryWatching(),
            Options.Create(new WatcherOptions { PollInterval = TimeSpan.FromMilliseconds(50) }),
            TimeProvider.System,
            NullLoggerFactory.Instance);
        var opened = await registry.OpenAsync(Url, Token);
        (await registry.GetCurrentAsync(opened.Id, Token)).ShouldBeSameAs(opened.Context);
        await using var subscription = watchers.Subscribe(opened.Id);
        await subscription.Watching;

        _repository.Git("config", "core.fsmonitor", "hook-command");

        (await NextAsync(subscription.Events)).ShouldBe(RepositoryChanges.Reopened | RepositoryChanges.All);
        registry.Get(opened.Id).Trust.IsRestricted.ShouldBeTrue();
    }

    [Fact]
    public async Task Watchers_GoOnAfterTheServerWasUnreachable()
    {
        var url = $"ssh://{_outage.Host}{_repository.Path}";
        var registry = new RepositoryRegistry(Infrastructure.Repositories.CreateOpener(_store));
        await using var _ = registry;
        using var failedPoll = new WarningSignal();
        await using var watchers = new RepositoryWatchers(
            registry,
            new SystemDirectoryWatching(),
            Options.Create(new WatcherOptions { PollInterval = TimeSpan.FromMilliseconds(50) }),
            TimeProvider.System,
            failedPoll);
        var repoId = (await registry.OpenAsync(url, Token)).Id;
        await using var subscription = watchers.Subscribe(repoId);
        await subscription.Watching;

        _outage.Start();
        await failedPoll.Logged.WaitAsync(TimeSpan.FromSeconds(10), Token);
        _outage.End();
        (await NextAsync(subscription.Events)).ShouldBe(RepositoryChanges.Reopened | RepositoryChanges.All);

        _repository.WriteFile("a.txt", "changed\n");
        (await NextAsync(subscription.Events)).ShouldBe(RepositoryChanges.Status);
    }

    [Fact]
    public async Task Watchers_StopWithoutAnErrorWhileTheServerIsUnreachable()
    {
        var registry = new RepositoryRegistry(Infrastructure.Repositories.CreateOpener(_store));
        await using var _ = registry;
        using var failedPoll = new WarningSignal();
        await using var watchers = new RepositoryWatchers(
            registry,
            new SystemDirectoryWatching(),
            Options.Create(new WatcherOptions { PollInterval = TimeSpan.FromMilliseconds(50) }),
            TimeProvider.System,
            failedPoll);
        var repoId = (await registry.OpenAsync($"ssh://{_outage.Host}{_repository.Path}", Token)).Id;
        await using var subscription = watchers.Subscribe(repoId);
        _outage.Start();
        await failedPoll.Logged.WaitAsync(TimeSpan.FromSeconds(10), Token);

        await Should.NotThrowAsync(() => watchers.StopAsync(repoId));
    }

    private static async Task<RepositoryChanges> NextAsync(ChannelReader<RepositoryEvent> events)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var next = await events.ReadAsync(timeout.Token);
        next.Failure.ShouldBeNull();
        return next.Changes;
    }

    private async Task<RepositoryContext> OpenAsync(string location)
    {
        var repository = await Infrastructure.Repositories.CreateOpener(_store).OpenAsync(location, Token);
        _opened.Add(repository);
        return repository;
    }
}
