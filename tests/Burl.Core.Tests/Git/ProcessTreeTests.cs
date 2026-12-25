using System.Diagnostics;
using System.Globalization;
using Burl.Core.Git;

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
        var descendants = new List<Process>();
        for (var i = 0; i < 3; i++)
        {
            var line = await process.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken);
            descendants.Add(Process.GetProcessById(int.Parse(line.ShouldNotBeNull(), CultureInfo.InvariantCulture)));
        }

        await ProcessTree.KillAsync(process);

        process.HasExited.ShouldBeTrue();
        foreach (var descendant in descendants)
        {
            using (descendant)
            {
                descendant.WaitForExit(TimeSpan.FromSeconds(10)).ShouldBeTrue();
            }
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
