using System.ComponentModel;
using System.Diagnostics;

namespace Burl.Core.Git;

/// <summary>Notices whether a process and its descendants do anything between two looks.</summary>
internal sealed class ProcessActivity(Process process)
{
    private HashSet<(long Process, long ProcessorTime)>? _last;

    /// <summary>
    /// Whether one of them started, ended or used the processor since the last call. <see langword="false"/> for the
    /// first call, and when the system does not tell.
    /// </summary>
    public bool HasWorked()
    {
        HashSet<(long Process, long ProcessorTime)> now;
        try
        {
            now = ProcessTree.ProcessorTimes(process);
        }
        catch (Win32Exception)
        {
            return false;
        }

        var hasWorked = _last is not null && !_last.SetEquals(now);
        _last = now;
        return hasWorked;
    }
}
