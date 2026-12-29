using System.Collections.Frozen;
using System.Diagnostics;
using Burl.Core.Git;

namespace Burl.Core.Writing;

/// <summary>
/// The turn to use the index of a working tree. git gives up at once when another process holds the lock file, and a
/// <c>git status</c> of an IDE or a shell prompt holds it for as long as it looks for untracked files. So a write waits for
/// its end before it starts; it is never run again after a failure, because it may have made a part of its changes.
/// <para>
/// Many commands use the index several times, and it is free in between: a switch moves HEAD after it has written the index,
/// and a merge that git gives up resets the files, and only then applies the local changes again. A write that takes
/// the lock in such a moment works on the wrong branch, or makes the other command fail half way. So it also waits
/// until nobody has written the index for a moment.
/// </para>
/// </summary>
internal sealed class IndexLock(string gitDirectory, GitOptions options)
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(20);

    private static readonly FrozenSet<string> Commands = FrozenSet.ToFrozenSet(
        [
            "add", "apply", "checkout", "cherry-pick", "commit", "merge", "read-tree", "rebase", "reset", "restore",
            "revert", "rm", "stash", "switch", "update-index", "write-tree",
        ],
        StringComparer.Ordinal);

    private readonly string _index = Path.Combine(gitDirectory, "index");
    private readonly string _lock = Path.Combine(gitDirectory, "index.lock");

    /// <summary>The index as it was after the last write of this application, or after the last one that it has waited for.</summary>
    private Version? _known;

    /// <param name="command">git's subcommand.</param>
    /// <returns>Whether it takes the lock.</returns>
    public static bool IsUsedBy(string command) => Commands.Contains(command);

    /// <summary>
    /// Before a command that takes the lock, waits until no other process uses the index, at most
    /// <see cref="GitOptions.IndexLockWait"/>. After that git may start anyway and report the lock.
    /// </summary>
    /// <param name="command">git's subcommand.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    public Task WaitAsync(string command, CancellationToken cancellationToken) =>
        IsUsedBy(command) ? WaitAsync(cancellationToken) : Task.CompletedTask;

    /// <summary>Waits as before a command that takes the lock.</summary>
    /// <returns>Whether another process has used the index meanwhile, or right before.</returns>
    public async Task<bool> WaitAsync(CancellationToken cancellationToken)
    {
        var hasWaited = false;
        var started = Stopwatch.GetTimestamp();
        var before = Version.Of(_index);
        Version? waitedFor = null;
        while (true)
        {
            while (File.Exists(_lock) && IsTimeLeft())
            {
                hasWaited = true;
                await Task.Delay(PollInterval, cancellationToken);
            }

            var now = Version.Of(_index);
            var rest = now == _known || now == waitedFor ? TimeSpan.Zero
                : now == before ? options.IndexQuietTime - now.Age
                : options.IndexQuietTime;
            if (rest <= TimeSpan.Zero || !IsTimeLeft())
            {
                _known = now;
                return hasWaited;
            }

            hasWaited = true;
            waitedFor = now;
            await Task.Delay(rest < options.IndexQuietTime ? rest : options.IndexQuietTime, cancellationToken);
        }

        bool IsTimeLeft() => Stopwatch.GetElapsedTime(started) < options.IndexLockWait;
    }

    /// <summary>Waits as before a command that takes the lock, for a change of files that git does not make.</summary>
    /// <exception cref="RepositoryLockedException">The index is still held.</exception>
    public async Task EnsureFreeAsync(CancellationToken cancellationToken)
    {
        await WaitAsync(cancellationToken);
        if (File.Exists(_lock))
        {
            throw new RepositoryLockedException(
                $"Another git process may be changing files: '{_lock}' exists. Nothing was written. Try again when that process has finished; if none runs, one has crashed, and you can delete the file.");
        }
    }

    /// <summary>Call it after a command of this application: nobody has to wait because of what it wrote.</summary>
    /// <param name="command">git's subcommand.</param>
    public void NoteOwn(string command)
    {
        if (IsUsedBy(command))
        {
            _known = Version.Of(_index);
        }
    }

    /// <summary>One state of the index: git replaces the file each time.</summary>
    private sealed record Version(DateTime WrittenAt, long Length)
    {
        /// <summary>Negative when the clock of the drive is ahead.</summary>
        public TimeSpan Age => DateTime.UtcNow - WrittenAt;

        /// <summary>A missing index has the time and length of no file.</summary>
        public static Version Of(string index)
        {
            var file = new FileInfo(index);
            return new Version(file.LastWriteTimeUtc, file.Exists ? file.Length : 0);
        }
    }
}
