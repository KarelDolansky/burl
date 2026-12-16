using System.Diagnostics;

namespace Burl.Core.Tests.Infrastructure;

internal static class GitProcesses
{
    /// <summary>git processes still running with <paramref name="directory"/> as working directory (Linux: from /proc).</summary>
    public static List<int> RunningIn(string directory)
    {
        if (!OperatingSystem.IsLinux())
        {
            // Elsewhere the repository's deletion in Dispose fails while a git process still uses the directory.
            return [];
        }

        var running = new List<int>();
        foreach (var process in Process.GetProcessesByName("git"))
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
}
