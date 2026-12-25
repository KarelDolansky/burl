using System.Collections.Frozen;
using System.Diagnostics;

namespace Burl.Core.Writing;

/// <summary>
/// The lock file of the index. git gives up at once when another process holds it, and a <c>git status</c> of an IDE or a
/// shell prompt holds it for as long as it looks for untracked files. So a write waits for its end before it starts;
/// it is never run again after a failure, because it may have made a part of its changes.
/// </summary>
internal static class IndexLock
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(20);

    private static readonly FrozenSet<string> Commands = FrozenSet.ToFrozenSet(
        [
            "add", "apply", "checkout", "cherry-pick", "commit", "merge", "pull", "rebase", "reset", "restore", "revert",
            "rm", "stash", "switch", "update-index",
        ],
        StringComparer.Ordinal);

    /// <summary>Waits until no process holds the index of the working tree, at most <paramref name="limit"/>, when the command takes the lock.</summary>
    /// <param name="gitDirectory">Git directory of the working tree.</param>
    /// <param name="command">git's subcommand.</param>
    /// <param name="limit">Time after which git may start anyway and report the lock.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    public static async Task WaitAsync(string gitDirectory, string command, TimeSpan limit, CancellationToken cancellationToken)
    {
        if (!Commands.Contains(command))
        {
            return;
        }

        var file = Path.Combine(gitDirectory, "index.lock");
        var started = Stopwatch.GetTimestamp();
        while (File.Exists(file) && Stopwatch.GetElapsedTime(started) < limit)
        {
            await Task.Delay(PollInterval, cancellationToken);
        }
    }
}
