using System.Text;
using System.Text.Json;
using Burl.Core.Git;
using Burl.Core.Processes;
using Burl.Core.Ssh;
using Burl.Core.Tests.Infrastructure;
using Burl.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Burl.Core.Tests.Ssh;

/// <summary>
/// Runs git through a stand-in for the OpenSSH client (tests/Burl.FakeSsh) that runs the remote command with a local
/// POSIX sh. It reads its settings from variables of the test process, so the class runs alone.
/// </summary>
[Collection(nameof(RunsAlone))]
public sealed class SshGitRunnerTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();
    private readonly DirectoryInfo _scratch = Directory.CreateTempSubdirectory("burl-ssh-test-");
    private readonly List<string> _variables = [];

    public SshGitRunnerTests()
    {
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Initial");
        SetVariable("BURL_FAKE_SSH_LOG", LogPath);
    }

    public void Dispose()
    {
        foreach (var variable in _variables)
        {
            Environment.SetEnvironmentVariable(variable, null);
        }

        _repository.Dispose();
        _scratch.Delete(recursive: true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string LogPath => Path.Combine(_scratch.FullName, "ssh.log");

    private string SocketDirectory => Path.Combine(_scratch.FullName, "sockets");

    [Fact]
    public async Task RunAsync_RunsGitOnTheServerWithTheSameOutputAsLocally()
    {
        await using var connections = Connections();
        var runner = Runner(new SshDestination(null, "server.test", null), connections);

        var remote = await runner.RunAsync(new GitRequest(_repository.Path, "rev-parse", "HEAD", "--show-toplevel"), Token);
        var local = await Runners.Create().RunAsync(new GitRequest(_repository.Path, "rev-parse", "HEAD", "--show-toplevel"), Token);

        Encoding.UTF8.GetString(remote.StandardOutput.Span).ShouldBe(Encoding.UTF8.GetString(local.StandardOutput.Span));
        var invocation = Invocations().Single();
        invocation.Destination.ShouldBe("server.test");
        invocation.Options.ShouldBe(["-T", "-o BatchMode=yes", "-o ConnectTimeout=15", "-o ServerAliveInterval=5", "-o ServerAliveCountMax=3"]);
    }

    [Fact]
    public async Task RunAsync_PassesEveryCharacterOfAnArgumentThroughTheRemoteShell()
    {
        const string text = "it's $HOME `id` \"x\" ; & | *.txt \\ ~";
        await using var connections = Connections();
        var runner = Runner(new SshDestination("alice", "server.test", 2222), connections);

        var result = await runner.RunAsync(new GitRequest(_repository.Path, "log", "-1", "--format=tformat:" + text), Token);

        Encoding.UTF8.GetString(result.StandardOutput.Span).ShouldBe(text + "\n");
        var invocation = Invocations().Single();
        invocation.Destination.ShouldBe("alice@server.test");
        invocation.Options.ShouldContain("-p 2222");
    }

    [Fact]
    public async Task RunInteractiveAsync_ReadsObjectsThroughOneSession()
    {
        await using var connections = Connections();
        var runner = Runner(new SshDestination(null, "server.test", null), connections);
        await using var objects = ObjectReaders.Create(runner, _repository.Path);

        var first = await objects.ReadAsync("HEAD:a.txt", Token);
        var second = await objects.ReadAsync("HEAD^{tree}", Token);

        first.ShouldNotBeNull();
        Encoding.UTF8.GetString(first.Content.Span).ShouldBe("a\n");
        second.ShouldNotBeNull();
        Invocations().Count.ShouldBe(1);
    }

    [Fact]
    public async Task RunAsync_ExpandsTheRemoteHomeDirectory()
    {
        SetVariable("BURL_FAKE_SSH_HOME", Path.GetDirectoryName(_repository.Path)!);
        await using var connections = Connections();
        var runner = Runner(new SshDestination(null, "server.test", null), connections);

        var result = await runner.RunAsync(new GitRequest("~/" + Path.GetFileName(_repository.Path), "rev-parse", "--is-inside-work-tree"), Token);

        Encoding.UTF8.GetString(result.StandardOutput.Span).ShouldBe("true\n");
    }

    [Theory]
    [InlineData("denied.example", SshFailure.Authentication, "refused the SSH keys")]
    [InlineData("unknown.example", SshFailure.HostKey, "Connect once with `ssh unknown.example`")]
    [InlineData("offline.example", SshFailure.Connection, "Could not resolve hostname")]
    public async Task RunAsync_ReportsWhySshFailed(string host, SshFailure failure, string message)
    {
        await using var connections = Connections();
        var runner = Runner(new SshDestination(null, host, null), connections);

        var exception = await Should.ThrowAsync<SshConnectionException>(() => runner.RunAsync(new GitRequest("/srv/repo", "status"), Token));

        exception.Failure.ShouldBe(failure);
        exception.Message.ShouldContain(message);
    }

    [Fact]
    public async Task RunAsync_ReportsAServerWithoutGit()
    {
        var empty = Directory.CreateDirectory(Path.Combine(_scratch.FullName, "empty-path"));
        SetVariable("BURL_FAKE_SSH_PATH", empty.FullName);
        await using var connections = Connections();
        var runner = Runner(new SshDestination(null, "server.test", null), connections);

        var exception = await Should.ThrowAsync<GitUnavailableException>(() => runner.RunAsync(new GitRequest(_repository.Path, "status"), Token));

        exception.Message.ShouldContain("git is not installed on server.test");
    }

    [Fact]
    public async Task RunAsync_ReportsAMissingDirectory()
    {
        await using var connections = Connections();
        var runner = Runner(new SshDestination(null, "server.test", null), connections);

        var exception = await Should.ThrowAsync<Burl.Core.Repositories.NotARepositoryException>(() =>
            runner.RunAsync(new GitRequest(Path.Combine(_scratch.FullName, "missing"), "status"), Token));

        exception.Message.ShouldContain("does not exist on server.test");
    }

    [Fact]
    public async Task RunAsync_RefusesCommandsThatAreNotReadOnly()
    {
        await using var connections = Connections();
        var runner = Runner(new SshDestination(null, "server.test", null), connections);

        await Should.ThrowAsync<GitCommandNotAllowedException>(() => runner.RunAsync(new GitRequest(_repository.Path, "gc"), Token));
        File.Exists(LogPath).ShouldBeFalse();
    }

    [Fact]
    public async Task SharedConnection_StartsOneMasterUsesItAndClosesItAtTheEnd()
    {
        var destination = new SshDestination(null, "server.test", null);
        var connections = Connections(share: true);
        var runner = Runner(destination, connections);

        await runner.RunAsync(new GitRequest(_repository.Path, "rev-parse", "HEAD"), Token);
        await WaitUntilAsync(() => Directory.Exists(SocketDirectory) && Directory.GetFiles(SocketDirectory).Length == 1);
        await runner.RunAsync(new GitRequest(_repository.Path, "rev-parse", "HEAD"), Token);
        await connections.DisposeAsync();

        var invocations = Invocations();
        var master = invocations.Single(i => i.Options.Contains("-N"));
        master.Options.ShouldContain("-o ControlMaster=yes");
        master.Options.ShouldContain("-o ControlPersist=600s");
        master.Options.ShouldContain("-f");
        invocations.Where(i => !i.Options.Contains("-O exit")).ShouldAllBe(i => i.Options.Contains("-o ServerAliveInterval=5") && i.Options.Contains("-o ServerAliveCountMax=3"));
        invocations.Where(i => i.Command.Length > 0).ShouldAllBe(i => i.Options.Contains("-o ControlMaster=no"));
        invocations.ShouldContain(i => i.Options.Contains("-O exit"));
        Directory.GetFiles(SocketDirectory).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadyConnection_RunsGitAsAConnectionOfItsOwn(bool share)
    {
        const string text = "it's $HOME `id` \"x\" ; & | *.txt \\ ~ ř";
        await using var connections = Connections(share, ready: 2);
        var runner = Runner(new SshDestination(null, "server.test", null), connections);
        var request = new GitRequest(_repository.Path, "log", "-1", "--format=tformat:" + text);
        await RunOnReadyConnectionAsync(async () =>
        {
            var result = await runner.RunAsync(request, Token);
            Encoding.UTF8.GetString(result.StandardOutput.Span).ShouldBe(text + "\n");
        });

        await RunOnReadyConnectionAsync(async () =>
        {
            await using var objects = ObjectReaders.Create(runner, _repository.Path);
            Encoding.UTF8.GetString((await objects.ReadAsync("HEAD:a.txt", Token))!.Content.Span).ShouldBe("a\n");
            (await objects.ReadAsync("HEAD^{tree}", Token)).ShouldNotBeNull();
        });

        await RunOnReadyConnectionAsync(async () =>
        {
            var exception = await Should.ThrowAsync<Burl.Core.Repositories.NotARepositoryException>(() =>
                runner.RunAsync(new GitRequest(Path.Combine(_scratch.FullName, "missing"), "status"), Token));
            exception.Message.ShouldContain("does not exist on server.test");
        });
    }

    [Fact]
    public async Task SharedConnection_IsReplacedAfterTheComputerSlept()
    {
        var time = new FakeTimeProvider();
        var request = new GitRequest(_repository.Path, "rev-parse", "HEAD");
        await using (var connections = Connections(share: true, ready: 1, time))
        {
            var runner = Runner(new SshDestination(null, "server.test", null), connections);
            await RunOnReadyConnectionAsync(() => runner.RunAsync(request, Token));
            var before = Directory.GetFiles(SocketDirectory).ShouldHaveSingleItem();

            time.AdjustTime(time.GetUtcNow() + TimeSpan.FromMinutes(10));
            await runner.RunAsync(request, Token);

            await WaitUntilAsync(() => Directory.GetFiles(SocketDirectory) is [var after] && after != before);
            await RunOnReadyConnectionAsync(() => runner.RunAsync(request, Token));
            Invocations().Where(i => i.Options.Contains("-O stop")).ShouldHaveSingleItem().Options.ShouldContain("-o ControlPath=" + before);
        }

        Directory.GetFiles(SocketDirectory).ShouldBeEmpty();
    }

    [Fact]
    public async Task RunInteractiveAsync_EndsTheSessionAfterTheComputerSlept()
    {
        var time = new FakeTimeProvider();
        await using var connections = Connections(timeProvider: time);
        await using var objects = ObjectReaders.Create(Runner(new SshDestination(null, "server.test", null), connections), _repository.Path);
        (await objects.ReadAsync("HEAD:a.txt", Token)).ShouldNotBeNull();

        time.AdjustTime(time.GetUtcNow() + TimeSpan.FromMinutes(10));
        time.Advance(TimeSpan.FromSeconds(2));

        // The session ends in the background; until then it still answers, as its connection is not really lost.
        for (var attempt = 0; attempt < 100 && Invocations().Count == 1; attempt++)
        {
            (await objects.ReadAsync("HEAD^{tree}", Token)).ShouldNotBeNull();
            await Task.Delay(20, Token);
        }

        Invocations().Count.ShouldBe(2);
    }

    [Fact]
    public async Task ReadyConnection_TakesNoCommandOfSeveralLines()
    {
        await using var connections = Connections(ready: 1);
        var runner = Runner(new SshDestination(null, "server.test", null), connections);
        await RunOnReadyConnectionAsync(() => runner.RunAsync(new GitRequest(_repository.Path, "rev-parse", "HEAD"), Token));

        var result = await runner.RunAsync(new GitRequest(_repository.Path, "log", "-1", "--format=tformat:a\nb"), Token);

        Encoding.UTF8.GetString(result.StandardOutput.Span).ShouldBe("a\nb\n");
        Invocations().Count(i => i.Command.Contains("tformat:a\nb", StringComparison.Ordinal)).ShouldBe(1);
    }

    [Fact]
    public async Task SharedConnection_IsLeftOutWhenSshCouldNotUseItsSocketPath()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "ssh shares no connections on Windows.");
        var options = Options.Create(FakeSsh.Options(share: true, Path.Combine(SocketDirectory, new string('d', 100))));
        await using var connections = new SshConnections(Program(share: true), options, TimeProvider.System, NullLogger<SshConnections>.Instance);

        await Runner(new SshDestination(null, "server.test", null), connections).RunAsync(new GitRequest(_repository.Path, "rev-parse", "HEAD"), Token);

        Invocations().ShouldHaveSingleItem().Options.ShouldNotContain(option => option.Contains("Control", StringComparison.Ordinal));
    }

    [Fact]
    public void RemoteCommand_RemovesAndSetsTheVariablesOfALocalRun()
    {
        var command = SshGitRunner.RemoteCommand(new GitRequest("/srv/repo", "status", "--porcelain=v2"));

        command.ShouldStartWith("unset GIT_DIR GIT_WORK_TREE ");
        command.ShouldContain("GIT_EDITOR GIT_SEQUENCE_EDITOR GIT_DIFF_OPTS; export GIT_OPTIONAL_LOCKS='0' GIT_TERMINAL_PROMPT='0' GIT_PAGER='cat' LC_ALL='C' GIT_NO_LAZY_FETCH='1' SSH_ASKPASS_REQUIRE='force'; ");
        command.ShouldContain("if cd -- '/srv/repo' 2>/dev/null; then exec git '--no-optional-locks'");
        command.ShouldContain("'status' '--ignore-submodules=dirty' '--porcelain=v2'; else echo ");
        command.ShouldNotContain("core.longpaths");
        command.ShouldNotContain("core.fileMode");
        SshGitRunner.RemoteCommand(new GitRequest("/srv/repo", "status") { SearchEnd = "/srv" }).ShouldContain(" GIT_CEILING_DIRECTORIES='/srv'; ");
    }

    private SshConnections Connections(bool share = false, int ready = 0, TimeProvider? timeProvider = null) =>
        new(Program(share), Options.Create(FakeSsh.Options(share, SocketDirectory, ready)), timeProvider ?? TimeProvider.System, NullLogger<SshConnections>.Instance);

    private SshProgram Program(bool share) =>
        new(Options.Create(FakeSsh.Options(share, SocketDirectory)), new ExecutableLocator(new ProcessSystemEnvironment()));

    private static SshGitRunner Runner(SshDestination destination, SshConnections connections) =>
        new(destination, connections, new GitOptions(), NullLogger.Instance);

    private List<Invocation> Invocations() =>
        File.Exists(LogPath)
            ? [.. ReadLog().Select(line => JsonSerializer.Deserialize<Invocation>(line, JsonSerializerOptions.Web)!)]
            : [];

    /// <summary>The stand-in locks the log while it adds a line.</summary>
    private string[] ReadLog()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return File.ReadAllLines(LogPath);
            }
            catch (IOException) when (attempt < 200)
            {
                Thread.Sleep(10);
            }
        }
    }

    /// <summary>Repeats <paramref name="run"/> until it needed no connection of its own.</summary>
    private async Task RunOnReadyConnectionAsync(Func<Task> run)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var before = OwnConnections();
            await run();
            if (OwnConnections() == before)
            {
                return;
            }

            await Task.Delay(50, Token);
        }

        Assert.Fail("No command ran on a waiting connection.");

        int OwnConnections() => Invocations().Count(i => i.Command.Contains("exec git", StringComparison.Ordinal));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 100 && !condition(); attempt++)
        {
            await Task.Delay(50, Token);
        }

        condition().ShouldBeTrue();
    }

    private void SetVariable(string name, string value)
    {
        _variables.Add(name);
        Environment.SetEnvironmentVariable(name, value);
    }

    private sealed record Invocation(string[] Options, string Destination, string Command);
}
