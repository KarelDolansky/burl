using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;

namespace Burl.Core.Git;

/// <summary>A running write: git with the hooks, filters and other programs that it started.</summary>
internal sealed class WriteProcesses : IAsyncDisposable
{
    private readonly Process _process;
    private readonly Task<ProcessJob?>? _job;
    private long[]? _last;

    /// <param name="process">git, which has just started.</param>
    public WriteProcesses(Process process)
    {
        _process = process;
        _job = OperatingSystem.IsWindows() ? HoldAsync(process) : null;
    }

    /// <summary>
    /// Whether one of them did anything since the last call. <see langword="false"/> for the first call, and when the
    /// system does not tell.
    /// </summary>
    public async Task<bool> HaveWorkedAsync()
    {
        long[] now;
        try
        {
            now = OperatingSystem.IsWindows() && await _job! is { } job ? job.Work() : ProcessTree.Work(_process);
        }
        catch (Win32Exception)
        {
            return false;
        }

        var haveWorked = _last is not null && !_last.AsSpan().SequenceEqual(now);
        _last = now;
        return haveWorked;
    }

    /// <summary>Stops them all and returns once they have exited. <paramref name="grace"/> is the time to clean up, which only Linux gives them.</summary>
    public async Task StopAsync(TimeSpan grace)
    {
        if (OperatingSystem.IsWindows() && await _job! is { } job)
        {
            await job.KillAsync();
        }

        await ProcessTree.StopAsync(_process, grace);
    }

    [SupportedOSPlatform("windows")]
    private static Task<ProcessJob?> HoldAsync(Process process) => Task.Run(() => ProcessJob.TryHold(process));

    public async ValueTask DisposeAsync()
    {
        if (OperatingSystem.IsWindows())
        {
            (await _job!)?.Dispose();
        }
    }
}
