using System.Net;
using System.Net.Sockets;
using Burl.Core.Git;
using Burl.Core.Tests.Infrastructure;
using Burl.Core.Writing;
using Burl.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Burl.Core.Tests.Writing;

public sealed class RepositoryCreatorTests : IDisposable
{
    private readonly TestRepository _source = TestRepository.Create();
    private readonly string _root = Directory.CreateTempSubdirectory("burl-create-").FullName;

    public RepositoryCreatorTests()
    {
        _source.WriteFile("a.txt", "a\n");
        _source.Commit("First");
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Target => Path.Combine(_root, "clone");

    private static RepositoryCreator Creator() =>
        new(Runners.Create(), Options.Create(new GitOptions()), NullLogger<RepositoryCreator>.Instance);

    public void Dispose()
    {
        _source.Dispose();
        TestDirectory.Delete(_root);
    }

    [Fact]
    public async Task CloneAsync_ChecksOutTheDefaultBranchInANewDirectory()
    {
        var directory = Path.Combine(_root, "new", "parent", "clone");

        var created = await Creator().CloneAsync(_source.Path, directory + Path.DirectorySeparatorChar, progress: null, Token);

        created.ShouldBe(directory);
        File.ReadAllText(Path.Combine(directory, "a.txt")).Trim().ShouldBe("a");
        GitCli.Expect(directory, null, "rev-parse", "HEAD").ShouldBe(_source.Git("rev-parse", "HEAD"));
        GitCli.Expect(directory, null, "remote").ShouldBe("origin");
    }

    [Fact]
    public async Task CloneAsync_SaysThatTheRepositoryIsThereWithoutAllFiles()
    {
        _source.Git("config", "user.name", "Alice Example");
        _source.Git("config", "user.email", "alice@example.com");
        _source.Git("update-ref", "HEAD", _source.WriteCommitWithLongName("Long"));

        var failure = await Should.ThrowAsync<CloneNotCheckedOutException>(() => Creator().CloneAsync(_source.Path, Target, progress: null, Token));

        failure.Message.ShouldStartWith($"The repository is in '{Target}', but git could not write all of its files.");
        failure.Output.ShouldContain(TestRepository.LongName);
        GitCli.Expect(Target, null, "rev-parse", "HEAD").ShouldBe(_source.Git("rev-parse", "HEAD"));
        GitCli.Run(Target, null, "restore", "--source=HEAD", "--staged", "--worktree", ":/a.txt").ExitCode.ShouldBe(0);
        GitCli.Expect(Target, null, "status", "--porcelain", "--", "a.txt").ShouldBeEmpty();
    }

    [Fact]
    public async Task CloneAsync_NamesFilesThatTheFileSystemTakesForTheSame()
    {
        Directory.CreateDirectory(Path.Combine(_root, "probe"));
        Assert.SkipUnless(Directory.Exists(Path.Combine(_root, "PROBE")), "The file system tells upper and lower case apart.");
        foreach (var name in (string[])["it's.txt", "It's.txt"])
        {
            _source.WriteFile("content", name);
            _source.Git("-c", "core.ignoreCase=false", "update-index", "--add", "--cacheinfo", $"100644,{_source.Git("hash-object", "-w", "content")},{name}");
        }

        _source.Git("-c", "user.name=Alice Example", "-c", "user.email=alice@example.com", "commit", "--quiet", "--message", "Same names");

        var failure = await Should.ThrowAsync<NamesCollideException>(() => Creator().CloneAsync(_source.Path, Target, progress: new Progress<string>(), Token));

        failure.Paths.ShouldBe(["It's.txt", "it's.txt"], ignoreOrder: true);
        failure.Message.ShouldStartWith($"The repository is in '{Target}', but ");
        GitCli.Expect(Target, null, "rev-parse", "HEAD").ShouldBe(_source.Git("rev-parse", "HEAD"));
    }

    [Fact]
    public async Task CloneAsync_UsesAnEmptyDirectoryAndLeavesOneWithFilesAlone()
    {
        Directory.CreateDirectory(Target);
        await Creator().CloneAsync(_source.Path, Target, progress: null, Token);
        File.Exists(Path.Combine(Target, "a.txt")).ShouldBeTrue();

        var used = Path.Combine(_root, "used");
        Directory.CreateDirectory(used);
        File.WriteAllText(Path.Combine(used, "mine.txt"), "mine");

        await Should.ThrowAsync<DirectoryNotUsableException>(() => Creator().CloneAsync(_source.Path, used, progress: null, Token));

        Directory.GetFileSystemEntries(used).ShouldBe([Path.Combine(used, "mine.txt")]);
    }

    [Theory]
    [InlineData("ext::sh -c touch% marker")]
    [InlineData("--upload-pack=touch marker")]
    [InlineData("unknown://example.com/repo")]
    [InlineData("relative/path")]
    [InlineData(" ")]
    public async Task CloneAsync_TakesOnlyNetworkUrlsAndExistingPaths(string source)
    {
        await Should.ThrowAsync<ArgumentException>(() => Creator().CloneAsync(source, Target, progress: null, Token));

        Directory.Exists(Target).ShouldBeFalse();
    }

    [Fact]
    public async Task CloneAsync_ReportsWhyGitFailed()
    {
        var empty = Path.Combine(_root, "empty");
        Directory.CreateDirectory(empty);

        var failure = await Should.ThrowAsync<RepositoryNotCreatedException>(() => Creator().CloneAsync(empty, Target, progress: null, Token));

        failure.Output.ShouldContain("fatal: ");
        failure.Output.ShouldContain("empty");
        Directory.Exists(Target).ShouldBeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CloneAsync_LeavesNothingBehindWhenItIsCancelled(bool directoryExists)
    {
        if (directoryExists)
        {
            Directory.CreateDirectory(Target);
        }

        using var server = new SilentServer();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var creator = Creator();
        var clone = creator.CloneAsync(server.Url, Target, progress: null, cancel.Token);
        await server.Connected.WaitAsync(Token);
        Directory.Exists(Path.Combine(Target, ".git")).ShouldBeTrue();

        await Should.ThrowAsync<DirectoryNotUsableException>(() => creator.CloneAsync(_source.Path, Target, progress: null, Token));
        await cancel.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(() => clone);

        Directory.Exists(Target).ShouldBe(directoryExists);
        Directory.GetFileSystemEntries(_root).Length.ShouldBe(directoryExists ? 1 : 0);
        await creator.CompleteAsync();
    }

    [Fact]
    public async Task CloneAsync_IgnoresTheConfigOfARepositoryAroundTheDirectory()
    {
        using var marker = new MarkerCommand();
        using var outer = TestRepository.Create();
        outer.Git("config", "core.sshCommand", marker.ShellCommand);
        outer.Git("config", "credential.helper", "!" + marker.ShellCommand);
        outer.Git("config", "core.hooksPath", outer.Path);

        await Should.ThrowAsync<Exception>(() =>
            Creator().CloneAsync("ssh://127.0.0.1:1/repo.git", Path.Combine(outer.Path, "inner"), progress: null, Token));

        marker.WasRun.ShouldBeFalse();
    }

    [Fact]
    public async Task InitializeAsync_CreatesARepositoryAroundTheFilesOfADirectory()
    {
        Directory.CreateDirectory(Target);
        File.WriteAllText(Path.Combine(Target, "notes.txt"), "notes");

        (await Creator().InitializeAsync(Target, Token)).ShouldBe(Target);

        GitCli.Expect(Target, null, "status", "--porcelain").ShouldBe("?? notes.txt");
    }

    [Fact]
    public async Task InitializeAsync_LeavesARepositoryAlone()
    {
        await Should.ThrowAsync<DirectoryNotUsableException>(() => Creator().InitializeAsync(_source.Path, Token));
        await Should.ThrowAsync<ArgumentException>(() => Creator().InitializeAsync("relative", Token));
    }

    /// <summary>An HTTP address that takes a connection and never answers.</summary>
    private sealed class SilentServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Task<Socket> _accepted;

        public SilentServer()
        {
            _listener.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/repo.git";
            _accepted = _listener.AcceptSocketAsync();
        }

        public string Url { get; }

        public Task Connected => _accepted;

        public void Dispose()
        {
            _listener.Dispose();
            if (_accepted.IsCompletedSuccessfully)
            {
                _accepted.Result.Dispose();
            }
        }
    }
}
