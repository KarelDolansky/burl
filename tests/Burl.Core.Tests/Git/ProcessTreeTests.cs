using System.Diagnostics;
using Burl.Core.Git;
using Burl.Testing;

namespace Burl.Core.Tests.Git;

public sealed class ProcessTreeTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WaitForExitAsync_ReturnsAfterTheProcessHasReleasedItsHandles(bool kill)
    {
        for (var round = 0; round < 100; round++)
        {
            using var process = StartWaitingGit();
            if (kill)
            {
                process.Kill();
            }
            else
            {
                process.StandardInput.Close();
            }

            await ProcessTree.WaitForExitAsync(process, TestContext.Current.CancellationToken);

            // Windows signals a process after it has closed its handles, and only this overload asks for the signal.
            process.WaitForExit(0).ShouldBeTrue($"round {round}");
        }
    }

    [Fact]
    public async Task KillAsync_EndsTheChildrenAndTheirChildren()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Uses a Unix shell.");
        var info = new ProcessStartInfo("sh") { UseShellExecute = false, RedirectStandardOutput = true };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("sleep 60 & echo $!; sh -c 'sleep 60 & echo $!; echo $$; wait' & wait");
        using var process = Process.Start(info) ?? throw new InvalidOperationException("sh did not start.");
        for (var started = 0; started < 3; started++)
        {
            (await process.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken)).ShouldNotBeNullOrEmpty();
        }

        await ProcessTree.KillAsync(process);

        process.HasExited.ShouldBeTrue();

        // The output ends with the last process that holds it. A process id says less: it stays until somebody reaps the process.
        (await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken))
            .ShouldBeEmpty();
    }

    /// <summary>
    /// The shell of Git for Windows starts a program through a process that ends at once, so nothing leads from git to the
    /// inner shell here.
    /// </summary>
    [Fact]
    public async Task AWrite_KnowsAndStopsAlsoTheProgramsOfAShell()
    {
        using var directory = TestRepository.Create();
        var alive = directory.FullPath("alive");
        directory.WriteFile("inner.sh", "exec 3> held\nwhile :; do echo x >> alive; sleep 0.1; done\n");
        var info = new ProcessStartInfo("git") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory.Path };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("alias.run=!sh inner.sh; echo ended >> alive");
        info.ArgumentList.Add("run");
        using var process = Process.Start(info) ?? throw new InvalidOperationException("git did not start.");
        await using var write = new WriteProcesses(process);
        (await write.HaveWorkedAsync()).ShouldBeFalse();
        await WaitForChangeAsync(alive);
        var seen = 0;
        for (var waited = Stopwatch.StartNew(); seen < 10 && waited.Elapsed < TimeSpan.FromSeconds(20);)
        {
            // Linux tells what runs now, and two looks between one sleep and the next are the same.
            await WaitForChangeAsync(alive);
            seen += await write.HaveWorkedAsync() ? 1 : 0;
        }

        await write.StopAsync(TimeSpan.FromSeconds(5));

        seen.ShouldBe(10);
        process.HasExited.ShouldBeTrue();
        Should.NotThrow(() => new FileStream(directory.FullPath("held"), FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose());
        var last = await File.ReadAllTextAsync(alive, TestContext.Current.CancellationToken);
        await Task.Delay(500, TestContext.Current.CancellationToken);
        (await File.ReadAllTextAsync(alive, TestContext.Current.CancellationToken)).ShouldBe(last);
    }

    private static async Task WaitForChangeAsync(string file)
    {
        static long LengthOf(string file) => new FileInfo(file) is { Exists: true } found ? found.Length : 0;
        var before = LengthOf(file);
        for (var waited = Stopwatch.StartNew(); LengthOf(file) == before;)
        {
            waited.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(30));
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task KillAsync_OfAProcessThatHasExitedReturns()
    {
        using var process = StartWaitingGit();
        process.StandardInput.Close();
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);

        await ProcessTree.KillAsync(process);

        process.ExitCode.ShouldBe(0);
    }

    /// <summary>A git that reads its input until the end and needs no repository. The child of a killed launcher ends with the input.</summary>
    private static Process StartWaitingGit()
    {
        var info = new ProcessStartInfo("git")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        };
        info.ArgumentList.Add("hash-object");
        info.ArgumentList.Add("--stdin");
        return Process.Start(info) ?? throw new InvalidOperationException("git did not start.");
    }
}
