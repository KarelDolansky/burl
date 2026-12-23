using System.Diagnostics;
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
