using System.Text;
using Burl.Core.Git;
using Burl.Core.Ssh;
using Burl.Core.Tests.Infrastructure;
using Burl.Testing;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Burl.Core.Tests.Git;

public sealed class GitObjectReaderTests : IAsyncDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly ObservedGitRunner _runner = new(Runners.Create());
    private readonly List<GitObjectReader> _readers = [];

    public async ValueTask DisposeAsync()
    {
        foreach (var reader in _readers)
        {
            await reader.DisposeAsync();
        }

        _runner.Dispose();
        _repository.Dispose();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ReadAsync_ReturnsContentAndInfo()
    {
        _repository.WriteFile("dir/file name ž.txt", "hello\n");
        _repository.Commit("Initial");

        var result = await CreateReader().ReadAsync("HEAD:dir/file name ž.txt", Token);

        result.ShouldNotBeNull();
        Encoding.UTF8.GetString(result.Content.Span).ShouldBe("hello\n");
        result.Info.ShouldBe(new GitObjectInfo(_repository.Git("rev-parse", "HEAD:dir/file name ž.txt"), "blob", 6));
    }

    [Fact]
    public async Task ReadAsync_ReturnsBinaryContentExactly()
    {
        var content = new byte[1024 * 1024 + 7];
        new Random(7).NextBytes(content);
        _repository.WriteFile("data.bin", content);
        _repository.Commit("Binary");

        var result = await CreateReader().ReadAsync("HEAD:data.bin", Token);

        result.ShouldNotBeNull().Content.ToArray().ShouldBe(content);
    }

    [Fact]
    public async Task ReadAsync_MissingObjectReturnsNullAndKeepsWorking()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Initial");
        var reader = CreateReader();

        (await reader.ReadAsync("HEAD:missing.txt", Token)).ShouldBeNull();
        (await reader.ReadAsync("HEAD:a.txt", Token)).ShouldNotBeNull();
        _runner.StreamingRequests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task NamesInTheIndexFollowWhatIsStaged()
    {
        _repository.WriteFile("a.txt", "committed\n");
        _repository.Commit("Initial");
        var reader = CreateReader();
        (await reader.GetInfoAsync(":a.txt", Token)).ShouldNotBeNull().ObjectId.ShouldBe(_repository.Git("rev-parse", "HEAD:a.txt"));
        (await reader.ReadAsync(":a.txt", Token)).ShouldNotBeNull();

        _repository.WriteFile("a.txt", "staged\n").WriteFile("new.txt", "new\n");
        _repository.Git("add", "a.txt", "new.txt");

        (await reader.GetInfoAsync(":a.txt", Token)).ShouldNotBeNull().ObjectId.ShouldBe(_repository.Git("rev-parse", ":a.txt"));
        Encoding.UTF8.GetString((await reader.ReadAsync(":a.txt", Token)).ShouldNotBeNull().Content.Span).ShouldBe("staged\n");
        (await reader.GetInfoAsync(":new.txt", Token)).ShouldNotBeNull();
        (await reader.GetInfoAsync("HEAD:new.txt", Token)).ShouldBeNull();
    }

    [Fact]
    public async Task GitlinkIsReportedAsSubmoduleAndTheReaderKeepsWorking()
    {
        // The submodule's commit lives in its own repository, not in this one.
        var commit = new string('1', TestRepository.IdLength);
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Initial");
        _repository.Git("update-index", "--add", "--cacheinfo", $"160000,{commit},libs/library");
        _repository.Git("commit", "--quiet", "--message", "Add gitlink");
        var reader = CreateReader();

        var info = await reader.GetInfoAsync("HEAD:libs/library", Token);
        var read = await reader.ReadAsync("HEAD:libs/library", Token);
        var after = await reader.ReadAsync("HEAD:a.txt", Token);

        if (InstalledGit.Version >= new GitVersion(2, 51, 0))
        {
            info.ShouldBe(new GitObjectInfo(commit, GitObjectInfo.SubmoduleType, 0));
            info.ShouldNotBeNull().IsSubmodule.ShouldBeTrue();
            read.ShouldNotBeNull().Content.Length.ShouldBe(0);
        }
        else
        {
            // Older git reports the commit of a submodule as a missing object.
            info.ShouldBeNull();
            read.ShouldBeNull();
        }

        Encoding.UTF8.GetString(after.ShouldNotBeNull().Content.Span).ShouldBe("a\n");
    }

    [Fact]
    public async Task GetInfoAsync_ReturnsTypeAndSize()
    {
        _repository.WriteFile("dir/a.txt", "12345\n");
        var commit = _repository.Commit("Initial");
        var reader = CreateReader();

        (await reader.GetInfoAsync("HEAD:dir/a.txt", Token)).ShouldBe(new GitObjectInfo(_repository.Git("rev-parse", "HEAD:dir/a.txt"), "blob", 6));
        (await reader.GetInfoAsync("HEAD:dir", Token)).ShouldNotBeNull().Type.ShouldBe("tree");
        (await reader.GetInfoAsync("HEAD", Token)).ShouldNotBeNull().ObjectId.ShouldBe(commit);
        (await reader.GetInfoAsync("HEAD:none", Token)).ShouldBeNull();
        _runner.StreamingRequests.ShouldHaveSingleItem().Arguments.ShouldBe(["cat-file", "--batch-check"]);
    }

    [Fact]
    public async Task ReadAsync_UsesOneProcessForManyObjects()
    {
        var names = CommitFiles(50);
        var reader = CreateReader();

        foreach (var name in names)
        {
            Encoding.UTF8.GetString((await reader.ReadAsync("HEAD:" + name, Token)).ShouldNotBeNull().Content.Span).ShouldBe(name);
        }

        _runner.StreamingRequests.ShouldHaveSingleItem().Arguments.ShouldBe(["cat-file", "--batch"]);
    }

    [Fact]
    public async Task ReadAsync_SerialisesConcurrentRequests()
    {
        var names = CommitFiles(40);
        var reader = CreateReader();

        var results = await Task.WhenAll(names.Select(async name =>
            (name, content: (await reader.ReadAsync("HEAD:" + name, Token)).ShouldNotBeNull().Content.ToArray())));

        results.ShouldAllBe(r => Encoding.UTF8.GetString(r.content) == r.name);
    }

    [Fact]
    public async Task ReadAsync_ServesCachedBlobsWithoutGit()
    {
        _repository.WriteFile("a.txt", "cached\n");
        _repository.Commit("Initial");
        var blob = _repository.Git("rev-parse", "HEAD:a.txt");
        var cache = new GitObjectCache(Options.Create(new GitOptions()));
        await using (var first = ObjectReaders.Create(_runner, _repository.Path, cache: cache))
        {
            await first.ReadAsync(blob, Token);
        }

        var noGit = Substitute.For<IGitRunner>();
        await using var second = ObjectReaders.Create(noGit, _repository.Path, cache: cache);

        Encoding.UTF8.GetString((await second.ReadAsync(blob, Token)).ShouldNotBeNull().Content.Span).ShouldBe("cached\n");
        (await second.GetInfoAsync(blob, Token)).ShouldBe(new GitObjectInfo(blob, "blob", 7));
        noGit.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public async Task ReadAsync_RestartsAProcessThatWasKilled()
    {
        _repository.WriteFile("a.txt", "a\n").WriteFile("b.txt", "b\n");
        _repository.Commit("Initial");
        var reader = CreateReader();
        await reader.ReadAsync("HEAD:a.txt", Token);

        await _runner.StopAllAsync();
        var result = await reader.ReadAsync("HEAD:b.txt", Token);

        Encoding.UTF8.GetString(result.ShouldNotBeNull().Content.Span).ShouldBe("b\n");
        _runner.StreamingRequests.Count.ShouldBe(2);
    }

    [Fact]
    public async Task AProcessThatIsNotUsedEndsAndTheNextRequestStartsAnother()
    {
        _repository.WriteFile("a.txt", "a\n").WriteFile("b.txt", "b\n");
        _repository.Commit("Initial");
        var time = new FakeTimeProvider();
        var limit = new GitOptions().ObjectReaderIdleLimit;
        await using var reader = ObjectReaders.Create(_runner, _repository.Path, time: time);
        await reader.ReadAsync("HEAD:a.txt", Token);
        await reader.GetInfoAsync("HEAD:a.txt", Token);

        time.Advance(limit / 2);
        await reader.ReadAsync("HEAD:b.txt", Token);
        _runner.StreamingRequests.Count.ShouldBe(2);

        time.Advance(limit);
        await _runner.AllEndedAsync().WaitAsync(TimeSpan.FromSeconds(10), Token);

        (await reader.ReadAsync("HEAD:a.txt", Token)).ShouldNotBeNull();
        _runner.StreamingRequests.Count.ShouldBe(3);
    }

    [Fact]
    public async Task RetireAsync_EndsTheProcessesAndTheNextOnesSoonAfterTheLastRequest()
    {
        _repository.WriteFile("a.txt", "a\n").WriteFile("b.txt", "b\n");
        _repository.Commit("Initial");
        var time = new FakeTimeProvider();
        await using var reader = ObjectReaders.Create(_runner, _repository.Path, time: time);
        await reader.ReadAsync("HEAD:a.txt", Token);
        await reader.GetInfoAsync("HEAD:a.txt", Token);

        await reader.RetireAsync();
        await _runner.AllEndedAsync().WaitAsync(TimeSpan.FromSeconds(10), Token);

        (await reader.ReadAsync("HEAD:a.txt", Token)).ShouldNotBeNull();
        (await reader.ReadAsync("HEAD:b.txt", Token)).ShouldNotBeNull();
        _runner.StreamingRequests.Count.ShouldBe(3);
        time.Advance(TimeSpan.FromSeconds(1));
        await _runner.AllEndedAsync().WaitAsync(TimeSpan.FromSeconds(10), Token);
    }

    [Fact]
    public async Task ReadAsync_CancelledRequestDoesNotBreakTheReader()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Initial");
        var reader = CreateReader();

        await Should.ThrowAsync<OperationCanceledException>(() => reader.ReadAsync("HEAD:a.txt", new CancellationToken(canceled: true)));
        (await reader.ReadAsync("HEAD:a.txt", Token)).ShouldNotBeNull();
    }

    [Fact]
    public async Task ReadAsync_AfterAnAbandonedLargeReadAnswersAtOnce()
    {
        _repository.WriteFile("large.txt", new string('x', 4 * 1024 * 1024)).WriteFile("small.txt", "s\n");
        _repository.Commit("Initial");
        await using var reader = ObjectReaders.Create(new StallingGitRunner(Runners.Create(), stallAfter: 1024 * 1024), _repository.Path);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var large = reader.ReadAsync("HEAD:large.txt", cancel.Token);
        await Task.Delay(TimeSpan.FromMilliseconds(500), Token);

        await cancel.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(() => large);
        var small = await reader.ReadAsync("HEAD:small.txt", Token).WaitAsync(TimeSpan.FromSeconds(3), Token);

        Encoding.UTF8.GetString(small.ShouldNotBeNull().Content.Span).ShouldBe("s\n");
    }

    [Fact]
    public async Task ReadAsync_RefusesObjectsOverTheLimitAndKeepsWorking()
    {
        _repository.WriteFile("large.txt", new string('x', 2000)).WriteFile("small.txt", "s\n");
        _repository.Commit("Initial");
        var reader = CreateReader(new GitOptions { MaxObjectBytes = 1000 });

        var exception = await Should.ThrowAsync<GitObjectTooLargeException>(() => reader.ReadAsync("HEAD:large.txt", Token));
        var small = await reader.ReadAsync("HEAD:small.txt", Token);

        exception.Info.ShouldNotBeNull().Size.ShouldBe(2000);
        small.ShouldNotBeNull();
        _runner.StreamingRequests.Count.ShouldBe(1);
    }

    [Theory]
    [InlineData("HEAD:a.txt\nHEAD:b.txt")]
    [InlineData("HEAD:a.txt\r")]
    [InlineData("")]
    public async Task ReadAsync_RejectsNamesThatWouldBreakTheProtocol(string name) =>
        await Should.ThrowAsync<ArgumentException>(() => CreateReader().ReadAsync(name, Token));

    [Fact]
    public async Task ReadAsync_OutsideARepositoryReportsGitsError()
    {
        var plain = Directory.CreateTempSubdirectory("burl-plain-");
        try
        {
            await using var reader = ObjectReaders.Create(_runner, plain.FullName);

            var exception = await Should.ThrowAsync<GitCommandFailedException>(() => reader.ReadAsync("HEAD:a.txt", Token));

            exception.StandardError.ShouldContain("not a git repository");
        }
        finally
        {
            plain.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task DisposeAsync_EndsTheGitProcesses()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Initial");
        var reader = ObjectReaders.Create(_runner, _repository.Path);
        await reader.ReadAsync("HEAD:a.txt", Token);
        await reader.GetInfoAsync("HEAD:a.txt", Token);

        await reader.DisposeAsync();

        GitProcesses.RunningIn(_repository.Path).ShouldBeEmpty();
        var closed = await Should.ThrowAsync<ObjectDisposedException>(() => reader.ReadAsync("HEAD:a.txt", Token));
        closed.ObjectName.ShouldBe(typeof(GitObjectReader).FullName);
    }

    [Fact]
    public async Task DisposeAsync_DoesNotFailWhenTheConnectionToTheServerWasLost()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Initial");
        var server = Substitute.For<IGitRunner>();
        async Task<GitResult> LoseConnectionAfterwardsAsync(GitRequest request, Func<Stream, Stream, CancellationToken, Task> session, CancellationToken cancellationToken)
        {
            await _runner.RunInteractiveAsync(request, session, cancellationToken);
            throw new SshConnectionException(new SshDestination(null, "server.test", null), SshFailure.Connection, "Connection closed");
        }

        server.RunInteractiveAsync(default!, default!, Token).ReturnsForAnyArgs(call =>
            LoseConnectionAfterwardsAsync(call.ArgAt<GitRequest>(0), call.ArgAt<Func<Stream, Stream, CancellationToken, Task>>(1), call.ArgAt<CancellationToken>(2)));
        var reader = ObjectReaders.Create(server, _repository.Path);
        await reader.ReadAsync("HEAD:a.txt", Token);

        await Should.NotThrowAsync(() => reader.DisposeAsync().AsTask());
    }

    private GitObjectReader CreateReader(GitOptions? options = null)
    {
        var reader = ObjectReaders.Create(_runner, _repository.Path, options);
        _readers.Add(reader);
        return reader;
    }

    /// <summary>Commits files whose content is their own name.</summary>
    private List<string> CommitFiles(int count)
    {
        var names = Enumerable.Range(0, count).Select(i => $"file-{i:000}.txt").ToList();
        foreach (var name in names)
        {
            _repository.WriteFile(name, name);
        }

        _repository.Commit("Files");
        return names;
    }
}
