using System.Diagnostics;

namespace Burl.Core.Tests.Infrastructure;

internal static class GitProcesses
{
    /// <summary>git processes still running with <paramref name="directory"/> as working directory (Linux: from /proc).</summary>
    public static List<int> RunningIn(string directory) => RunningIn(directory, () => Process.GetProcessesByName("git"));

    /// <summary>All processes still running with <paramref name="directory"/> as working directory, also filters and hooks.</summary>
    public static List<int> AllRunningIn(string directory) => RunningIn(directory, Process.GetProcesses);

    private static List<int> RunningIn(string directory, Func<Process[]> processes)
    {
        if (!OperatingSystem.IsLinux())
        {
            // Elsewhere the repository's deletion in Dispose fails while a git process still uses the directory.
            return [];
        }

        var running = new List<int>();
        foreach (var process in processes())
        {
            using (process)
            {
                try
                {
                    var cwd = new DirectoryInfo($"/proc/{process.Id}/cwd").ResolveLinkTarget(returnFinalTarget: true)?.FullName;
                    if (string.Equals(cwd, directory, StringComparison.Ordinal))
                    {
                        running.Add(process.Id);
                    }
                }
                catch (IOException)
                {
                    // The process exited meanwhile.
                }
                catch (UnauthorizedAccessException)
                {
                    // Another user's process.
                }
            }
        }

        return running;
    }

    /// <summary>Processes started at or after <paramref name="since"/>, as "name pid start" lines, for failure messages.</summary>
    public static string StartedSince(DateTime since)
    {
        var lines = new List<string>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.StartTime >= since)
                    {
                        lines.Add($"{process.ProcessName} {process.Id} {process.StartTime:HH:mm:ss.fff}");
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // Exited meanwhile, or not accessible.
                }
            }
        }

        return lines.Count == 0 ? "none" : string.Join(", ", lines);
    }
}
