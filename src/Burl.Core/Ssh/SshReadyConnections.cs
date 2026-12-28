using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Burl.Core.Git;

namespace Burl.Core.Ssh;

/// <summary>
/// Connections that wait for one command: a login takes many round trips, and a session on a shared connection one, so
/// both happen before the command is known. The login shell on the server prints a marker, reads one line and runs it;
/// the rest of standard input, the output and the exit code are the command's. A connection that was used is replaced
/// in the background, and one that nobody used for <paramref name="lifetime"/> is closed.
/// </summary>
/// <param name="start">Starts ssh with a remote command.</param>
/// <param name="count">Connections kept ready per server.</param>
/// <param name="lifetime">How long a connection waits for a command.</param>
/// <param name="timeProvider">Clock of the lifetime and of the pause after a failure.</param>
internal sealed class SshReadyConnections(Func<SshDestination, string, Process> start, int count, TimeSpan lifetime, TimeProvider timeProvider) : IAsyncDisposable
{
    private const string WaitCommand = "printf 'burl-ready\\n'; IFS= read -r burl_command && eval \"$burl_command\"";

    /// <summary>The pause after a connection that failed, so that a server which refuses the key is not asked again and again.</summary>
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(30);

    /// <summary>How long logging in may take.</summary>
    private static readonly TimeSpan LoginTimeout = TimeSpan.FromMinutes(1);

    private static readonly byte[] Marker = "burl-ready\n"u8.ToArray();

    private readonly Lock _lock = new();
    private readonly Dictionary<SshDestination, Server> _servers = [];
    private readonly HashSet<Task> _work = [];
    private readonly CancellationTokenSource _disposing = new();
    private bool _disposed;

    /// <summary>
    /// Sends <paramref name="command"/> to a waiting connection and starts another one in its place.
    /// </summary>
    /// <returns>The process that now runs the command, or null when no connection is ready or the command has several lines.</returns>
    public Process? TryRun(SshDestination destination, string command)
    {
        try
        {
            if (command.Contains('\n', StringComparison.Ordinal))
            {
                return null;
            }

            var line = Encoding.UTF8.GetBytes(command + "\n");
            while (Take(destination) is { } process)
            {
                if (TrySend(process, line))
                {
                    return process;
                }

                Track(EndAsync(process));
            }

            return null;
        }
        finally
        {
            Refill(destination);
        }
    }

    /// <summary>Ends the waiting connections, and those that are being made as soon as they are there; the next command starts new ones.</summary>
    public void Renew()
    {
        List<Waiting> waiting;
        lock (_lock)
        {
            waiting = [.. _servers.Values.SelectMany(server => server.Ready)];
            foreach (var server in _servers.Values)
            {
                server.Ready.Clear();
            }

            _servers.Clear();
        }

        foreach (var connection in waiting)
        {
            connection.Dispose();
            Track(EndAsync(connection.Process));
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        await _disposing.CancelAsync();
        Renew();
        while (Pending() is { Length: > 0 } pending)
        {
            await Task.WhenAll(pending);
        }

        _disposing.Dispose();
    }

    /// <summary>False when the connection was lost while it waited. On Windows, writing to a process that has ended can succeed.</summary>
    private static bool TrySend(Process process, byte[] line)
    {
        if (process.HasExited)
        {
            return false;
        }

        try
        {
            process.StandardInput.BaseStream.Write(line);
            process.StandardInput.BaseStream.Flush();
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private Process? Take(SshDestination destination)
    {
        lock (_lock)
        {
            if (!_servers.TryGetValue(destination, out var server) || server.Ready.First is not { } oldest)
            {
                return null;
            }

            server.Ready.RemoveFirst();
            oldest.Value.Dispose();
            return oldest.Value.Process;
        }
    }

    /// <summary>Starts the missing connections; only one until the server has accepted a login.</summary>
    private void Refill(SshDestination destination)
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            if (!_servers.TryGetValue(destination, out var server))
            {
                _servers[destination] = server = new Server();
            }

            if (server.FailedAt is { } failed && timeProvider.GetElapsedTime(failed) < RetryAfter)
            {
                return;
            }

            for (var missing = (server.Accepts ? count : 1) - server.Ready.Count - server.Starting; missing > 0; missing--)
            {
                server.Starting++;
                Track(Task.Run(() => OpenAsync(destination, server)));
            }
        }
    }

    private async Task OpenAsync(SshDestination destination, Server server)
    {
        Process? process = null;
        var ready = false;
        try
        {
            process = start(destination, WaitCommand);
            ready = await ReadMarkerAsync(process);
        }
        catch (Exception ex) when (ex is GitUnavailableException or Win32Exception or IOException or OperationCanceledException)
        {
            // The command that needs a connection connects itself and reports why it cannot.
        }

        var isKept = false;
        lock (_lock)
        {
            var acceptedBefore = server.Accepts;
            server.Starting--;
            server.Accepts = ready;
            server.FailedAt = ready ? null : timeProvider.GetTimestamp();
            if (ready && _servers.GetValueOrDefault(destination) == server)
            {
                isKept = true;
                var waiting = new Waiting(process!);
                server.Ready.AddLast(waiting);
                Track(ExpireAsync(server, waiting));

                // Later ones are missing only because nobody used them.
                if (!acceptedBefore)
                {
                    Refill(destination);
                }
            }
        }

        if (!isKept && process is not null)
        {
            await EndAsync(process);
        }
    }

    /// <summary>Whether the shell on the server waits for a command; reads nothing after the marker.</summary>
    private async Task<bool> ReadMarkerAsync(Process process)
    {
        using var timeout = new CancellationTokenSource(LoginTimeout, timeProvider);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, _disposing.Token);
        var printed = new byte[Marker.Length];
        var length = await process.StandardOutput.BaseStream.ReadAtLeastAsync(printed, printed.Length, throwOnEndOfStream: false, stop.Token);
        return length == printed.Length && printed.AsSpan().SequenceEqual(Marker);
    }

    private async Task ExpireAsync(Server server, Waiting waiting)
    {
        try
        {
            await Task.Delay(lifetime, timeProvider, waiting.Taken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        bool removed;
        lock (_lock)
        {
            removed = server.Ready.Remove(waiting);
        }

        if (removed)
        {
            waiting.Dispose();
            await EndAsync(waiting.Process);
        }
    }

    private static async Task EndAsync(Process process)
    {
        using (process)
        using (process.StandardInput.BaseStream)
        using (process.StandardOutput.BaseStream)
        {
            await ProcessTree.KillAsync(process);
        }
    }

    /// <summary>Remembers background work until it ends, so that disposing can wait for it.</summary>
    private void Track(Task task)
    {
        lock (_lock)
        {
            _work.Add(task);
        }

        _ = task.ContinueWith(
            ended =>
            {
                lock (_lock)
                {
                    _work.Remove(ended);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private Task[] Pending()
    {
        lock (_lock)
        {
            return [.. _work];
        }
    }

    private sealed class Server
    {
        public LinkedList<Waiting> Ready { get; } = new();

        public int Starting { get; set; }

        /// <summary>The last login succeeded.</summary>
        public bool Accepts { get; set; }

        public long? FailedAt { get; set; }
    }

    private sealed class Waiting(Process process) : IDisposable
    {
        private readonly CancellationTokenSource _taken = new();

        public Process Process { get; } = process;

        /// <summary>Cancelled by <see cref="Dispose"/>, once the connection does not wait any more; the process goes on.</summary>
        public CancellationToken Taken => _taken.Token;

        public void Dispose()
        {
            _taken.Cancel();
            _taken.Dispose();
        }
    }
}
