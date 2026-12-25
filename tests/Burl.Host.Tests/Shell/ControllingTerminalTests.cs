using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Burl.Host.Hosting;
using Burl.Testing;
using Microsoft.Win32.SafeHandles;

namespace Burl.Host.Tests.Shell;

[SupportedOSPlatform("linux")]
public sealed partial class ControllingTerminalTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("burl-terminal-");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => TestDirectory.Delete(_directory.FullName);

    [Fact]
    public async Task Burl_started_in_a_terminal_gives_it_up_so_that_nothing_git_runs_can_ask_there()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Elsewhere there is no controlling terminal to give up.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
        limit.CancelAfter(Timeout);
        using var terminal = File.OpenHandle("/dev/ptmx", FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        UnlockTerminal(terminal).ShouldBe(0);
        var name = new byte[64];
        ReadTerminalName(terminal, name, (nuint)name.Length).ShouldBe(0);

        // The shell owns the terminal and Burl is one of its processes, as after typing its name.
        var info = new ProcessStartInfo("sh") { UseShellExecute = false, RedirectStandardOutput = true };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("""exec setsid --ctty --wait sh -c '"$0" --browser --print-start-url & echo $!; wait' "$1" < "$0" """);
        info.ArgumentList.Add(Encoding.ASCII.GetString(name).TrimEnd('\0'));
        info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "burl"));
        info.Environment[Variable(AppPaths.StateDirectoryKey)] = _directory.FullName;
        info.Environment[Variable(AppPaths.ConfigDirectoryKey)] = Path.Combine(_directory.FullName, "config");
        using var shell = Process.Start(info).ShouldNotBeNull();
        var burl = int.Parse((await shell.StandardOutput.ReadLineAsync(limit.Token)).ShouldNotBeNull(), CultureInfo.InvariantCulture);
        try
        {
            (await shell.StandardOutput.ReadLineAsync(limit.Token)).ShouldNotBeNull().ShouldContain("http://");

            var (parent, terminalOfBurl) = Read(burl);
            Read(parent).Terminal.ShouldNotBe(0);
            terminalOfBurl.ShouldBe(0);
        }
        finally
        {
            using var process = Process.GetProcessById(burl);
            process.Kill();
            await shell.WaitForExitAsync(limit.Token);
        }
    }

    private static string Variable(string key) => key.Replace(":", "__", StringComparison.Ordinal);

    /// <summary>From <c>/proc/&lt;pid&gt;/stat</c>; the terminal is 0 when there is none.</summary>
    private static (int Parent, int Terminal) Read(int process)
    {
        var stat = File.ReadAllText($"/proc/{process}/stat");
        var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
        return (int.Parse(fields[1], CultureInfo.InvariantCulture), int.Parse(fields[4], CultureInfo.InvariantCulture));
    }

    [LibraryImport("libc", EntryPoint = "unlockpt")]
    private static partial int UnlockTerminal(SafeFileHandle terminal);

    [LibraryImport("libc", EntryPoint = "ptsname_r")]
    private static partial int ReadTerminalName(SafeFileHandle terminal, [Out] byte[] name, nuint length);
}
