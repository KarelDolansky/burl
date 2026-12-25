using System.Diagnostics;
using System.Text;
using Burl.Core.Git;
using Burl.Core.Tests.Infrastructure;
using Burl.Testing;

namespace Burl.Core.Tests.Git;

public sealed class LocalGitRunnerTests : IDisposable
{
    private readonly TestRepository _repository = TestRepository.Create();

    public void Dispose() => _repository.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RunAsync_ReturnsStandardOutputBytes()
    {
        _repository.WriteFile("a.txt", "one\n");
        var commit = _repository.Commit("Initial");

        var result = await Runners.Create().RunAsync(new GitRequest(_repository.Path, "rev-parse", "HEAD"), Token);

        result.ExitCode.ShouldBe(0);
        Encoding.UTF8.GetString(result.StandardOutput.Span).TrimEnd('\n').ShouldBe(commit);
    }

    [Fact]
    public async Task RunAsync_RefusesDisallowedCommandBeforeStartingAProcess()
    {
        var runner = Runners.Create(new GitOptions { ExecutablePath = Path.Combine(_repository.Path, "no-such-git") });
        var request = new GitRequest(_repository.Path, "commit", "--allow-empty", "-m", "x");

        await Should.ThrowAsync<GitCommandNotAllowedException>(() => runner.RunAsync(request, Token));
    }

    [Theory]
    [InlineData(false, "add", "--all", "--", "a.txt")]
    [InlineData(true, "status")]
    [InlineData(true, "commit", "--allow-empty", "-m", "x")]
    public async Task RunAsync_ChecksReadsAndWritesAgainstTheirOwnAllowlist(bool writes, params string[] command)
    {
        var runner = Runners.Create(new GitOptions { ExecutablePath = Path.Combine(_repository.Path, "no-such-git") });

        await Should.ThrowAsync<GitCommandNotAllowedException>(() => runner.RunAsync(new GitRequest(_repository.Path, command) { Writes = writes }, Token));
    }

    [Fact]
    public async Task RunAsync_DisallowedCommitLeavesRepositoryUnchanged()
    {
        _repository.WriteFile("a.txt", "one\n");
        var head = _repository.Commit("Initial");

        await Should.ThrowAsync<GitCommandNotAllowedException>(() =>
            Runners.Create().RunAsync(new GitRequest(_repository.Path, "commit", "--allow-empty", "-m", "x"), Token));

        _repository.Git("rev-parse", "HEAD").ShouldBe(head);
    }

    [Theory]
    [InlineData("status --porcelain=v2 -z --branch --untracked-files=all")]
    [InlineData("diff")]
    [InlineData("diff --numstat -z")]
    [InlineData("diff -U0 HEAD")]
    [InlineData("diff --cached --name-status")]
    [InlineData("blame --porcelain a.txt")]
    [InlineData("ls-files -z --others --exclude-standard")]
    [InlineData("check-attr --all -- a.txt")]
    [InlineData("submodule status")]
    [InlineData("stash list")]
    public async Task ReadCommands_NeverWriteTheIndex(string command)
    {
        _repository.WriteFile("a.txt", "one\n").WriteFile("b.txt", "two\n");
        _repository.Commit("Initial");
        _repository.WriteFile("b.txt", "changed\n");
        MakeIndexStale();
        var index = IndexSnapshot.Take(_repository);

        await Runners.Create().RunAsync(new GitRequest(_repository.Path, command.Split(' ')), Token);

        IndexSnapshot.Take(_repository).ShouldBe(index);
        File.Exists(Path.Combine(_repository.GitDirectory, "index.lock")).ShouldBeFalse();
    }

    [Theory]
    [InlineData("status --porcelain")]
    [InlineData("diff --numstat")]
    public void PlainGit_RewritesAStaleIndex(string command)
    {
        // Control for ReadCommands_NeverWriteTheIndex: without Burl's options these commands do write.
        _repository.WriteFile("a.txt", "one\n").WriteFile("b.txt", "two\n");
        _repository.Commit("Initial");
        _repository.WriteFile("b.txt", "changed\n");
        MakeIndexStale();
        var index = IndexSnapshot.Take(_repository);

        _repository.Git(command.Split(' '));

        IndexSnapshot.Take(_repository).ShouldNotBe(index);
    }

    [Fact]
    public async Task RunAsync_PassesTheGlobalConfigurationOnTheCommandLine()
    {
        var result = await Runners.Create().RunAsync(
            new GitRequest(_repository.Path, "config", "--list", "--show-origin"),
            Token);

        var lines = Encoding.UTF8.GetString(result.StandardOutput.Span).Split('\n');
        lines.ShouldContain("command line:\tcore.quotepath=false");
        lines.ShouldContain("command line:\tcolor.ui=never");
        lines.ShouldContain("command line:\tcore.pager=cat");
        lines.ShouldContain("command line:\tlog.showsignature=false");
        lines.ShouldContain("command line:\tdiff.autorefreshindex=false");
    }

    [Fact]
    public async Task RunAsync_PlacesConfigOverridesBeforeTheSubcommand()
    {
        var request = new GitRequest(_repository.Path, "config", "--get", "burl.test")
        {
            ConfigOverrides = [new("burl.test", "override")],
        };

        var result = await Runners.Create().RunAsync(request, Token);

        Encoding.UTF8.GetString(result.StandardOutput.Span).ShouldBe("override\n");
    }

    [Fact]
    public async Task RunAsync_PrintsNonAsciiPathsUnquoted()
    {
        const string name = "žluťoučký kůň.txt";
        _repository.WriteFile(name, "text\n");
        _repository.Commit("Unicode name");

        var result = await Runners.Create().RunAsync(new GitRequest(_repository.Path, "ls-files"), Token);

        Encoding.UTF8.GetString(result.StandardOutput.Span).ShouldBe(name + "\n");
    }

    [Fact]
    public async Task RunAsync_FailingCommandThrowsWithCommandAndStandardError()
    {
        var request = new GitRequest(_repository.Path, "show", "no-such-revision");

        var exception = await Should.ThrowAsync<GitCommandFailedException>(() => Runners.Create().RunAsync(request, Token));

        exception.ExitCode.ShouldBe(128);
        exception.Command.ShouldBe("git show no-such-revision");
        exception.StandardError.ShouldContain("no-such-revision");
    }

    [Fact]
    public async Task RunAsync_AcceptsExitCodesListedInTheRequest()
    {
        var request = new GitRequest(_repository.Path, "config", "--get", "burl.missing")
        {
            SuccessExitCodes = new HashSet<int> { 0, 1 },
        };

        var result = await Runners.Create().RunAsync(request, Token);

        result.ExitCode.ShouldBe(1);
        result.StandardOutput.Length.ShouldBe(0);
    }

    [Fact]
    public async Task RunAsync_WritesStandardInput()
    {
        _repository.WriteFile("a.txt", "content\n");
        _repository.Commit("Initial");
        var blob = _repository.Git("rev-parse", "HEAD:a.txt");
        var request = new GitRequest(_repository.Path, "cat-file", "--batch-check")
        {
            StandardInput = new MemoryStream(Encoding.ASCII.GetBytes(blob + "\n")),
        };

        var result = await Runners.Create().RunAsync(request, Token);

        Encoding.ASCII.GetString(result.StandardOutput.Span).ShouldBe($"{blob} blob 8\n");
    }

    [Fact]
    public async Task RunAsync_ReportsTheErrorWhenGitExitsBeforeReadingAllInput()
    {
        var notARepository = Directory.CreateTempSubdirectory("burl-plain-");
        try
        {
            var request = new GitRequest(notARepository.FullName, "cat-file", "--batch")
            {
                StandardInput = new MemoryStream(new byte[8 * 1024 * 1024]),
            };

            var exception = await Should.ThrowAsync<GitCommandFailedException>(() => Runners.Create().RunAsync(request, Token));

            exception.StandardError.ShouldContain("not a git repository");
        }
        finally
        {
            notARepository.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task RunStreamingAsync_StreamsLargeOutput()
    {
        var content = new byte[4 * 1024 * 1024];
        new Random(42).NextBytes(content);
        _repository.WriteFile("large.bin", content);
        _repository.Commit("Large");

        long total = 0;
        var result = await Runners.Create().RunStreamingAsync(
            new GitRequest(_repository.Path, "cat-file", "blob", "HEAD:large.bin"),
            async (stdout, ct) =>
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await stdout.ReadAsync(buffer, ct)) > 0)
                {
                    total += read;
                }
            },
            Token);

        result.ExitCode.ShouldBe(0);
        result.StandardOutput.Length.ShouldBe(0);
        total.ShouldBe(content.Length);
    }

    [Fact]
    public async Task RunStreamingAsync_ReaderThatCancelsAndReturnsEndsAsCancelled()
    {
        _repository.WriteFile("large.bin", new byte[4 * 1024 * 1024]);
        _repository.Commit("Large");
        var request = new GitRequest(_repository.Path, "cat-file", "blob", "HEAD:large.bin") { Timeout = TimeSpan.FromMinutes(1) };
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);

        // The reader has what it needs: it stops git, reads until the killed git's output ends and returns normally,
        // so the runner finds git already exited (with the exit code of a killed process).
        await Should.ThrowAsync<OperationCanceledException>(() => Runners.Create().RunStreamingAsync(
            request,
            async (stdout, ct) =>
            {
                await stdout.ReadExactlyAsync(new byte[16], ct);
                await cancellation.CancelAsync();
                await stdout.CopyToAsync(Stream.Null, Token);
                while (GitProcesses.RunningIn(_repository.Path).Count > 0)
                {
                    await Task.Delay(10, Token);
                }

                await Task.Delay(200, Token);
            },
            cancellation.Token));

        GitProcesses.RunningIn(_repository.Path).ShouldBeEmpty();
    }

    public static TheoryData<bool> ReaderFailsSynchronously => [true, false];

    [Theory]
    [MemberData(nameof(ReaderFailsSynchronously))]
    public async Task RunStreamingAsync_ReaderFailureStopsGitAndSurfaces(bool synchronously)
    {
        _repository.WriteFile("large.bin", new byte[4 * 1024 * 1024]);
        _repository.Commit("Large");
        var request = new GitRequest(_repository.Path, "cat-file", "blob", "HEAD:large.bin") { Timeout = TimeSpan.FromMinutes(1) };
        Func<Stream, CancellationToken, Task> reader = synchronously
            ? (_, _) => throw new InvalidDataException("reader failed")
            : async (stdout, ct) =>
            {
                await stdout.ReadExactlyAsync(new byte[16], ct);
                throw new InvalidDataException("reader failed");
            };
        var stopwatch = Stopwatch.StartNew();

        await Should.ThrowAsync<InvalidDataException>(() => Runners.Create().RunStreamingAsync(request, reader, Token));

        stopwatch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(20));
        GitProcesses.RunningIn(_repository.Path).ShouldBeEmpty();
    }

    [Fact]
    public async Task RunInteractiveAsync_ExchangesRequestsAndAnswers()
    {
        _repository.WriteFile("a.txt", "content\n");
        _repository.Commit("Initial");
        var blob = _repository.Git("rev-parse", "HEAD:a.txt");
        var answers = new List<string>();

        var result = await Runners.Create().RunInteractiveAsync(
            new GitRequest(_repository.Path, "cat-file", "--batch-check"),
            async (input, output, ct) =>
            {
                using var reader = new StreamReader(output, leaveOpen: true);
                foreach (var name in new[] { "HEAD:a.txt", "HEAD:none" })
                {
                    await input.WriteAsync(Encoding.UTF8.GetBytes(name + "\n"), ct);
                    await input.FlushAsync(ct);
                    answers.Add((await reader.ReadLineAsync(ct))!);
                }
            },
            Token);

        result.ExitCode.ShouldBe(0);
        answers.ShouldBe([$"{blob} blob 8", "HEAD:none missing"]);
    }

    [Fact]
    public async Task RunInteractiveAsync_RefusesDisallowedCommandsAndPresetInput()
    {
        var runner = Runners.Create();

        await Should.ThrowAsync<GitCommandNotAllowedException>(() =>
            runner.RunInteractiveAsync(new GitRequest(_repository.Path, "fast-import"), (_, _, _) => Task.CompletedTask, Token));
        await Should.ThrowAsync<ArgumentException>(() =>
            runner.RunInteractiveAsync(
                new GitRequest(_repository.Path, "cat-file", "--batch") { StandardInput = new MemoryStream() },
                (_, _, _) => Task.CompletedTask,
                Token));
    }

    [Fact]
    public async Task RunAsync_TimeoutStopsAHangingCommand()
    {
        var request = new GitRequest(_repository.Path, "cat-file", "--batch")
        {
            StandardInput = new EndlessStream(),
            Timeout = TimeSpan.FromSeconds(1),
        };
        var stopwatch = Stopwatch.StartNew();

        var exception = await Should.ThrowAsync<GitTimeoutException>(() => Runners.Create().RunAsync(request, Token));

        exception.Message.ShouldContain("git cat-file --batch");
        stopwatch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task RunAsync_TimeoutCountsFromTheLastProgress()
    {
        var steady = await SwitchAsync("#!/bin/sh\nfor step in 1 2 3 4 5 6 7 8; do echo \"step $step\" >&2; sleep 0.5; done\n", TimeSpan.FromSeconds(3));
        steady.ShouldContain("step 8");

        var exception = await Should.ThrowAsync<GitTimeoutException>(() =>
            SwitchAsync("#!/bin/sh\necho started >&2\nsleep 30\n", TimeSpan.FromSeconds(1)));
        exception.Message.ShouldContain("reported no progress for 1 s");

        async Task<IReadOnlyCollection<string>> SwitchAsync(string hook, TimeSpan timeout)
        {
            using var repository = TestRepository.Create();
            repository.WriteFile("a.txt", "a\n");
            repository.Commit("Add a");
            repository.Git("branch", "topic");
            repository.WriteHook("post-checkout", hook);
            var progress = new ProgressLines();
            var request = new GitRequest(repository.Path, "switch", "--quiet", "--no-guess", "topic")
            {
                Writes = true,
                StandardErrorProgress = progress,
                Timeout = timeout,
            };
            await Runners.Create().RunAsync(request, Token);
            return progress.Lines;
        }
    }

    [Fact]
    public async Task RunAsync_CallerCancellationStopsAHangingCommand()
    {
        var request = new GitRequest(_repository.Path, "cat-file", "--batch")
        {
            StandardInput = new EndlessStream(),
            Timeout = TimeSpan.FromMinutes(1),
        };
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        cancellation.CancelAfter(TimeSpan.FromMilliseconds(300));
        var stopwatch = Stopwatch.StartNew();

        var exception = await Should.ThrowAsync<OperationCanceledException>(() => Runners.Create().RunAsync(request, cancellation.Token));

        exception.ShouldNotBeOfType<GitTimeoutException>();
        stopwatch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(20));
    }

    [Theory]
    [InlineData("sleep 30")]
    [InlineData("trap '' TERM; sleep 30")]
    public async Task RunAsync_AStoppedWriteRemovesItsLockAndLeavesNoProcess(string filterScript)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Elsewhere a write is killed at once.");
        var filter = new SlowFilter(_repository, filterScript);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var write = Runners.Create().RunAsync(new GitRequest(_repository.Path, "switch", "--quiet", "--no-guess", "topic") { Writes = true }, cancellation.Token);
        await filter.StartedAsync(Token);
        File.Exists(filter.IndexLock).ShouldBeTrue();
        await cancellation.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(() => write);

        File.Exists(filter.IndexLock).ShouldBeFalse();
        GitProcesses.AllRunningIn(_repository.Path).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_AProgramThatAHookLeftRunningIsNeitherWaitedForNorEnded(bool chatty)
    {
        Assert.SkipWhen(InstalledGit.Version == new GitVersion(2, 36, 0), "This git itself waits for the output of its hooks.");
        _repository.WriteFile("a.txt", "a\n");
        _repository.Commit("Add a");
        _repository.Git("branch", "topic");
        var output = chatty ? "echo waiting; " : string.Empty;
        _repository.WriteHook("post-checkout", $"#!/bin/sh\necho from the hook\n(until [ -e go ]; do {output}sleep 0.1; done; echo late; echo late; touch finished) &\n");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
        limit.CancelAfter(TimeSpan.FromSeconds(30));

        var result = await Runners.Create().RunAsync(
            new GitRequest(_repository.Path, "switch", "--quiet", "--no-guess", "topic") { Writes = true },
            limit.Token);

        result.StandardError.ShouldContain("from the hook");
        GC.Collect();
        GC.WaitForPendingFinalizers();
        _repository.WriteFile("go", string.Empty);
        while (!File.Exists(_repository.FullPath("finished")))
        {
            await Task.Delay(50, limit.Token);
        }
    }

    [Theory]
    [InlineData("*.txt")]
    [InlineData("a?.txt")]
    [InlineData("[ab]1.txt")]
    [InlineData(":(exclude)nothing")]
    public async Task RunAsync_PathsAreLiteral(string name)
    {
        _repository.WriteFile("a1.txt", "a\n").WriteFile("b1.txt", "b\n");
        _repository.Commit("Initial");

        var result = await Runners.Create().RunAsync(new GitRequest(_repository.Path, "ls-files", "-z", "--", name), Token);

        result.StandardOutput.Length.ShouldBe(0);
    }

    [Fact]
    public async Task RunAsync_CheckIgnoreTakesPathNames()
    {
        _repository.WriteFile(".gitignore", "*.log\nbuild/\n").WriteFile("tracked.log", "t\n");
        _repository.Git("add", "--force", "tracked.log");

        var result = await Runners.Create().RunAsync(
            new GitRequest(_repository.Path, "check-ignore", "--stdin", "-z")
            {
                StandardInput = new MemoryStream(Encoding.UTF8.GetBytes("debug.log\0build/out.bin\0src/app.ts\0tracked.log\0")),
                SuccessExitCodes = new HashSet<int> { 0, 1 },
            },
            Token);

        Encoding.UTF8.GetString(result.StandardOutput.Span).ShouldBe("debug.log\0build/out.bin\0");
    }

    [Fact]
    public async Task RunAsync_NameWithPatternCharactersMatchesOnlyItself()
    {
        // '*' cannot be in a Windows file name, but other systems commit such names: they come as index entries.
        _repository.WriteFile("content.txt", "x\n");
        var blob = _repository.Git("hash-object", "-w", "content.txt").Trim();
        _repository.Git("-c", "core.protectNTFS=false", "update-index", "--add", "--cacheinfo", $"100644,{blob},a*.txt");
        _repository.Git("-c", "core.protectNTFS=false", "update-index", "--add", "--cacheinfo", $"100644,{blob},ab.txt");

        var result = await Runners.Create().RunAsync(new GitRequest(_repository.Path, "ls-files", "-z", "--", "a*.txt"), Token);

        Encoding.UTF8.GetString(result.StandardOutput.Span).ShouldBe("a*.txt\0");
    }

    [Fact]
    public async Task RunAsync_StoppedCommandReleasesTheWorkingDirectory()
    {
        // Deleting the directory fails on Windows while any git process (also a launcher's child) still uses it.
        for (var round = 0; round < 10; round++)
        {
            var repository = TestRepository.Create();
            var request = new GitRequest(repository.Path, "cat-file", "--batch")
            {
                StandardInput = new EndlessStream(),
                Timeout = TimeSpan.FromMilliseconds(200),
            };
            var started = DateTime.Now;

            await Should.ThrowAsync<GitTimeoutException>(() => Runners.Create().RunAsync(request, Token));

            Should.NotThrow(repository.Dispose, $"Processes started in this round: {GitProcesses.StartedSince(started)}");
        }
    }

    [Fact]
    public async Task RunAsync_MissingExecutableThrowsGitUnavailable()
    {
        var runner = Runners.Create(new GitOptions { ExecutablePath = Path.Combine(_repository.Path, "no-such-git") });

        var exception = await Should.ThrowAsync<GitUnavailableException>(() =>
            runner.RunAsync(new GitRequest(_repository.Path, "version"), Token));

        exception.Message.ShouldContain("no-such-git");
    }

    /// <summary>Moves every tracked file's modification time into the past, so the index's cached stat data no longer matches.</summary>
    private void MakeIndexStale()
    {
        var past = DateTime.UtcNow.AddHours(-1);
        foreach (var file in _repository.Git("ls-files").Split('\n'))
        {
            File.SetLastWriteTimeUtc(_repository.FullPath(file), past);
        }
    }

    private sealed record IndexSnapshot(string Content, DateTime LastWriteUtc)
    {
        public static IndexSnapshot Take(TestRepository repository)
        {
            var path = Path.Combine(repository.GitDirectory, "index");
            return new IndexSnapshot(Convert.ToHexString(File.ReadAllBytes(path)), File.GetLastWriteTimeUtc(path));
        }
    }
}
