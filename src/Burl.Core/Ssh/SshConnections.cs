using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Burl.Core.Git;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Burl.Core.Ssh;

/// <summary>
/// Shares one SSH connection per server between git commands (Linux). A master connection is started in the background
/// the first time a server is used (<c>ControlMaster=yes</c>, <c>ControlPersist</c>); commands use it when its socket is
/// there and connect on their own otherwise (<c>ControlMaster=no</c>). Commands never start the master themselves: a
/// persisting master keeps the standard error of the process that started it open, so reading a command's errors to
/// their end would wait for the master to exit. The masters Burl started are closed when it exits.
/// </summary>
public sealed partial class SshConnections(SshProgram program, IOptions<SshOptions> options, ILogger<SshConnections> logger) : IAsyncDisposable
{
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(30);
    private readonly SshOptions _options = options.Value;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, (SshDestination Destination, DateTimeOffset Started)> _masters = new(StringComparer.Ordinal);
    private string? _directory;
    private bool _ownsDirectory;

    /// <summary>The ssh options of a command to <paramref name="destination"/>; starts the shared connection if needed.</summary>
    public IReadOnlyList<string> CommandOptions(SshDestination destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (!_options.ShareConnections)
        {
            return [];
        }

        var socket = SocketPath(destination);
        if (!File.Exists(socket))
        {
            StartMaster(destination, socket);
        }

        return ["-o", "ControlMaster=no", "-o", $"ControlPath={socket}"];
    }

    public async ValueTask DisposeAsync()
    {
        KeyValuePair<string, (SshDestination Destination, DateTimeOffset Started)>[] started;
        lock (_lock)
        {
            started = [.. _masters];
            _masters.Clear();
        }

        foreach (var (socket, (destination, _)) in started)
        {
            if (!File.Exists(socket))
            {
                continue;
            }

            await StopMasterAsync(destination, socket).ConfigureAwait(false);
        }

        if (_ownsDirectory && System.IO.Directory.Exists(_directory))
        {
            System.IO.Directory.Delete(_directory, recursive: true);
        }
    }

    private async Task StopMasterAsync(SshDestination destination, string socket)
    {
        using var process = Process.Start(StartInfo(["-o", $"ControlPath={socket}", "-O", "exit", .. PortArguments(destination), "--", destination.Target]));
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

        var persist = string.Create(CultureInfo.InvariantCulture, $"{(int)_options.ConnectionPersist.TotalSeconds}s");
        var timeout = string.Create(CultureInfo.InvariantCulture, $"{(int)_options.ConnectTimeout.TotalSeconds}");
        string[] arguments =
        [
            "-o", "BatchMode=yes",
            "-o", $"ConnectTimeout={timeout}",
            "-o", "ControlMaster=yes",
            "-o", $"ControlPath={socket}",
            "-o", $"ControlPersist={persist}",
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
            LogMasterFailed(logger, destination, ex.Message);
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
            LogMasterStarted(logger, destination, process.ExitCode);
        }
    }

    private ProcessStartInfo StartInfo(IReadOnlyList<string> arguments)
    {
        var info = new ProcessStartInfo(program.Locate())
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetTempPath(),
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        return info;
    }

    internal static IReadOnlyList<string> PortArguments(SshDestination destination) =>
        destination.Port is { } port ? ["-p", port.ToString(CultureInfo.InvariantCulture)] : [];

    private string SocketPath(SshDestination destination)
    {
        var name = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(destination.ToString())))[..16];
        return Path.Combine(Directory(), name);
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

    [LoggerMessage(Level = LogLevel.Debug, Message = "Shared SSH connection to {Destination}: ssh exited with {ExitCode}")]
    private static partial void LogMasterStarted(ILogger logger, SshDestination destination, int exitCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cannot start the shared SSH connection to {Destination}: {Reason}")]
    private static partial void LogMasterFailed(ILogger logger, SshDestination destination, string reason);
}
