using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Burl.Core.Git;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Burl.Core.Ssh;

/// <summary>
/// Runs commands on servers through ssh. On Linux one connection per server is shared between them: a master connection is started in the background
/// the first time a server is used (<c>ControlMaster=yes</c>, <c>ControlPersist</c>); commands use it when its socket is
/// there and connect on their own otherwise (<c>ControlMaster=no</c>). Commands never start the master themselves: a
/// persisting master keeps the standard error of the process that started it open, so reading a command's errors to
/// their end would wait for the master to exit. The masters Burl started are closed when it exits. Commands run on
/// connections that already wait for one (<see cref="SshReadyConnections"/>), shared or not. After the computer slept no
/// command starts on a connection from before: the server or a router may have forgotten it, which ssh would notice only
/// after <see cref="KeepAliveAttempts"/> questions.
/// </summary>
public sealed partial class SshConnections : IAsyncDisposable
{
    /// <summary>Unanswered questions for a sign of life after which a connection is lost (<c>ServerAliveCountMax</c>).</summary>
    public const int KeepAliveAttempts = 3;

    /// <summary>
    /// The longest socket path ssh can use, in bytes: a Unix socket address holds 107, and ssh adds 17 while it creates
    /// the socket. With a longer <c>ControlPath</c> ssh runs no command at all.
    /// </summary>
    private const int MaxSocketPath = 90;

    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(30);
    private readonly SshProgram _program;
    private readonly ILogger<SshConnections> _logger;
    private readonly SshOptions _options;
    private readonly SshReadyConnections? _ready;
    private readonly SleepWatch _sleep;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, (SshDestination Destination, DateTimeOffset Started)> _masters = new(StringComparer.Ordinal);
    private readonly List<Task> _leaving = [];
    private int _wakes;
    private CancellationTokenSource _untilSleep = new();
    private string? _directory;
    private bool _ownsDirectory;
    private bool _reportedLongPath;

    public SshConnections(SshProgram program, IOptions<SshOptions> options, TimeProvider timeProvider, ILogger<SshConnections> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _program = program;
        _logger = logger;
        _options = options.Value;
        _ready = _options.ReadyConnections > 0
            ? new SshReadyConnections(Connect, _options.ReadyConnections, _options.ConnectionPersist, timeProvider)
            : null;
        _sleep = new SleepWatch(_options.KeepAliveInterval * KeepAliveAttempts, LeaveConnections, timeProvider);
    }

    /// <summary>Cancelled after the computer slept, for a connection that waits: the server or a router may have forgotten it.</summary>
    public CancellationToken UntilSleep
    {
        get
        {
            _sleep.Check();
            lock (_lock)
            {
                return _untilSleep.Token;
            }
        }
    }

    /// <summary>
    /// Starts ssh with <paramref name="command"/> for the server's POSIX login shell, with all three standard streams
    /// redirected: through the shared connection when it is there (and starts that if needed), or on a connection that
    /// waits for a command.
    /// </summary>
    /// <exception cref="GitUnavailableException">ssh is missing or cannot be started.</exception>
    public Process Start(SshDestination destination, string command)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(command);

        _sleep.Check();

        // Until the shared connection is there, every connection that is made ready would be a login of its own.
        var ready = SharedSocket(destination) is not { } socket || File.Exists(socket) ? _ready : null;
        return ready?.TryRun(destination, command) ?? Connect(destination, command);
    }

    private Process Connect(SshDestination destination, string command)
    {
        string[] arguments = ["-T", .. ConnectionOptions(), .. SharingOptions(SharedSocket(destination)), .. PortArguments(destination), "--", destination.Target, command];
        var info = StartInfo(arguments);
        try
        {
            return Process.Start(info) ?? throw _program.Unavailable("no process was started", null);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw _program.Unavailable(ex.Message, ex);
        }
    }

    /// <summary>The options of every connection: ssh never asks the user and notices a server that is gone.</summary>
    private string[] ConnectionOptions() =>
    [
        "-o", "BatchMode=yes",
        "-o", $"ConnectTimeout={Seconds(_options.ConnectTimeout)}",
        "-o", $"ServerAliveInterval={Seconds(_options.KeepAliveInterval)}",
        "-o", string.Create(CultureInfo.InvariantCulture, $"ServerAliveCountMax={KeepAliveAttempts}"),
    ];

    private static string Seconds(TimeSpan time) => ((int)time.TotalSeconds).ToString(CultureInfo.InvariantCulture);

    private static string[] SharingOptions(string? socket) =>
        socket is null ? [] : ["-o", "ControlMaster=no", "-o", $"ControlPath={socket}"];

    /// <summary>The socket of the shared connection, which is started if needed; null where connections are not shared.</summary>
    private string? SharedSocket(SshDestination destination)
    {
        if (!_options.ShareConnections)
        {
            return null;
        }

        var socket = SocketPath(destination);
        if (!OperatingSystem.IsWindows() && Encoding.UTF8.GetByteCount(socket) > MaxSocketPath)
        {
            ReportLongPath(socket);
            return null;
        }

        if (!File.Exists(socket))
        {
            StartMaster(destination, socket);
        }

        return socket;
    }

    /// <summary>
    /// Commands that run go on, in case their connection is still there: <c>-O stop</c> ends a shared connection after
    /// its last command. The next one gets another socket.
    /// </summary>
    private void LeaveConnections()
    {
        _ready?.Renew();
        lock (_lock)
        {
            _wakes++;
            _leaving.RemoveAll(task => task.IsCompleted);
            _leaving.Add(_untilSleep.CancelAsync());
            _untilSleep = new CancellationTokenSource();
            _leaving.AddRange(_masters.Where(master => File.Exists(master.Key)).Select(master => ControlAsync("stop", master.Value.Destination, master.Key)));
        }
    }

    public async ValueTask DisposeAsync()
    {
        _sleep.Dispose();
        if (_ready is not null)
        {
            await _ready.DisposeAsync().ConfigureAwait(false);
        }

        KeyValuePair<string, (SshDestination Destination, DateTimeOffset Started)>[] started;
        Task[] leaving;
        lock (_lock)
        {
            started = [.. _masters];
            _masters.Clear();
            leaving = [.. _leaving];
        }

        await Task.WhenAll(leaving).ConfigureAwait(false);
        _untilSleep.Dispose();

        foreach (var (socket, (destination, _)) in started)
        {
            if (!File.Exists(socket))
            {
                continue;
            }

            await ControlAsync("exit", destination, socket).ConfigureAwait(false);
        }

        if (_ownsDirectory && System.IO.Directory.Exists(_directory))
        {
            System.IO.Directory.Delete(_directory, recursive: true);
        }
    }

    /// <summary>Sends <paramref name="command"/> to a shared connection.</summary>
    private async Task ControlAsync(string command, SshDestination destination, string socket)
    {
        using var process = Process.Start(StartInfo(["-o", $"ControlPath={socket}", "-O", command, .. PortArguments(destination), "--", destination.Target]));
        if (process is null)
        {
            return;
        }

        process.StandardInput.Close();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill();
        }
    }

    private void StartMaster(SshDestination destination, string socket)
    {
        lock (_lock)
        {
            if (_masters.TryGetValue(socket, out var last) && DateTimeOffset.UtcNow - last.Started < RetryAfter)
            {
                return;
            }

            _masters[socket] = (destination, DateTimeOffset.UtcNow);
        }

        string[] arguments =
        [
            .. ConnectionOptions(),
            "-o", "ControlMaster=yes",
            "-o", $"ControlPath={socket}",
            "-o", $"ControlPersist={Seconds(_options.ConnectionPersist)}s",
            "-N", "-f",
            .. PortArguments(destination),
            "--", destination.Target,
        ];
        Process process;
        try
        {
            process = Process.Start(StartInfo(arguments)) ?? throw new InvalidOperationException("ssh did not start.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or GitUnavailableException)
        {
            LogMasterFailed(_logger, destination, ex.Message);
            return;
        }

        // The backgrounded master keeps these pipes; closing Burl's ends lets it write without anyone waiting.
        process.StandardInput.Close();
        process.StandardOutput.Close();
        process.StandardError.Close();
        _ = WatchMasterAsync(process, destination);
    }

    private async Task WatchMasterAsync(Process process, SshDestination destination)
    {
        using (process)
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
            LogMasterStarted(_logger, destination, process.ExitCode);
        }
    }

    private ProcessStartInfo StartInfo(IReadOnlyList<string> arguments)
    {
        var info = new ProcessStartInfo(_program.Locate())
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            WorkingDirectory = Path.GetTempPath(),
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        return info;
    }

    private static IReadOnlyList<string> PortArguments(SshDestination destination) =>
        destination.Port is { } port ? ["-p", port.ToString(CultureInfo.InvariantCulture)] : [];

    private string SocketPath(SshDestination destination)
    {
        var name = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(destination.ToString())))[..16];
        var wakes = Volatile.Read(ref _wakes);
        return Path.Combine(Directory(), wakes == 0 ? name : string.Create(CultureInfo.InvariantCulture, $"{name}-{wakes}"));
    }

    private string Directory()
    {
        lock (_lock)
        {
            if (_directory is null)
            {
                var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
                if (!string.IsNullOrEmpty(_options.SocketDirectory))
                {
                    _directory = CreatePrivate(_options.SocketDirectory);
                }
                else if (!string.IsNullOrEmpty(runtime))
                {
                    _directory = CreatePrivate(Path.Combine(runtime, "burl-ssh"));
                }
                else
                {
                    // A fixed name in the shared temp directory could have been created by another user first.
                    _directory = System.IO.Directory.CreateTempSubdirectory("burl-ssh-").FullName;
                    _ownsDirectory = true;
                }
            }

            return _directory;
        }
    }

    private static string CreatePrivate(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            System.IO.Directory.CreateDirectory(directory);
        }
        else
        {
            System.IO.Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return directory;
    }

    private void ReportLongPath(string socket)
    {
        lock (_lock)
        {
            if (_reportedLongPath)
            {
                return;
            }

            _reportedLongPath = true;
        }

        LogPathTooLong(_logger, socket);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "SSH connections are not shared: the socket path {Socket} is too long")]
    private static partial void LogPathTooLong(ILogger logger, string socket);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Shared SSH connection to {Destination}: ssh exited with {ExitCode}")]
    private static partial void LogMasterStarted(ILogger logger, SshDestination destination, int exitCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cannot start the shared SSH connection to {Destination}: {Reason}")]
    private static partial void LogMasterFailed(ILogger logger, SshDestination destination, string reason);
}
