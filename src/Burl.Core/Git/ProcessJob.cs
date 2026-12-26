using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Burl.Core.Git;

/// <summary>
/// Holds a process and every program that it starts together in a Windows job object. The ids of the parents do not lead to
/// all of them: the shell of Git for Windows starts a program through a process that ends at once.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed partial class ProcessJob : IDisposable
{
    private readonly SafeFileHandle _job;

    private ProcessJob(SafeFileHandle job) => _job = job;

    /// <summary>
    /// Takes a process that has just started and what it has started since. The job has no limits: its programs go on when
    /// it is disposed or Burl ends, and one that asks for it may leave (a daemon that outlives git).
    /// </summary>
    /// <returns><see langword="null"/> when Windows refuses, for example because the process has already exited.</returns>
    public static ProcessJob? TryHold(Process process)
    {
        var job = CreateJobObject(0, 0);
        var limits = new ExtendedLimits { Flags = LimitBreakawayOk };
        if (job.IsInvalid
            || !SetInformationJobObject(job, ExtendedLimitInformation, in limits, (uint)Marshal.SizeOf<ExtendedLimits>())
            || !AssignProcessToJobObject(job, process.SafeHandle))
        {
            job.Dispose();
            return null;
        }

        // A program started before its parent was in the job is outside of it, and so is all that it starts.
        var known = ProcessTree.Known(process);
        while (ProcessTree.OpenNewDescendants(known) is { Count: > 0 } found)
        {
            foreach (var descendant in found)
            {
                using (descendant)
                {
                    AssignProcessToJobObject(job, descendant);
                }
            }
        }

        return new ProcessJob(job);
    }

    /// <summary>Numbers that change whenever one of the programs starts, ends, uses the processor, reads or writes.</summary>
    /// <exception cref="Win32Exception">Windows does not tell.</exception>
    public long[] Work() =>
        QueryInformationJobObject(_job, BasicAndIoAccountingInformation, out Accounting done, (uint)Marshal.SizeOf<Accounting>(), 0)
            ? [done.TotalProcesses, done.ActiveProcesses, done.TotalUserTime + done.TotalKernelTime, (long)(done.Io.Reads + done.Io.Writes + done.Io.Others)]
            : throw new Win32Exception(Marshal.GetLastPInvokeError());

    /// <summary>Kills the programs and waits until all of them have exited.</summary>
    public async Task KillAsync()
    {
        List<SafeProcessHandle> running;
        do
        {
            running = OpenProcesses();
            try
            {
                TerminateJobObject(_job, ProcessTree.KilledExitCode);
                foreach (var process in running)
                {
                    await ProcessTree.WaitForExitAsync(process, CancellationToken.None);
                }
            }
            finally
            {
                running.ForEach(process => process.Dispose());
            }
        }
        while (running.Count > 0);
    }

    public void Dispose() => _job.Dispose();

    private List<SafeProcessHandle> OpenProcesses()
    {
        // With more processes than fit, Windows fills the list with the first ones; the next round finds the others.
        QueryInformationJobObject(_job, BasicProcessIdList, out ProcessIds ids, (uint)Marshal.SizeOf<ProcessIds>(), 0);
        var opened = new List<SafeProcessHandle>();
        foreach (var id in ids.List[..(int)ids.Count])
        {
            var process = ProcessTree.Open((int)id);

            // Another process can have the id by now.
            if (!process.IsInvalid && IsProcessInJob(process, _job, out var isInJob) && isInJob)
            {
                opened.Add(process);
            }
            else
            {
                process.Dispose();
            }
        }

        return opened;
    }

    private const int BasicProcessIdList = 3;
    private const int BasicAndIoAccountingInformation = 8;
    private const int ExtendedLimitInformation = 9;
    private const uint LimitBreakawayOk = 0x800;

    [LibraryImport("kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true)]
    private static partial SafeFileHandle CreateJobObject(nint attributes, nint name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInformationJobObject(SafeFileHandle job, int kind, in ExtendedLimits limits, uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryInformationJobObject(SafeFileHandle job, int kind, out Accounting accounting, uint size, nint returned);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryInformationJobObject(SafeFileHandle job, int kind, out ProcessIds ids, uint size, nint returned);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsProcessInJob(SafeProcessHandle process, SafeFileHandle job, [MarshalAs(UnmanagedType.Bool)] out bool isInJob);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateJobObject(SafeFileHandle job, int exitCode);

    /// <summary>JOBOBJECT_BASIC_AND_IO_ACCOUNTING_INFORMATION.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Accounting
    {
        public long TotalUserTime;
        public long TotalKernelTime;
        public long PeriodUserTime;
        public long PeriodKernelTime;
        public uint TotalPageFaults;
        public uint TotalProcesses;
        public uint ActiveProcesses;
        public uint TotalTerminatedProcesses;
        public IoCounters Io;
    }

    /// <summary>IO_COUNTERS.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong Reads;
        public ulong Writes;
        public ulong Others;
        public ulong ReadBytes;
        public ulong WrittenBytes;
        public ulong OtherBytes;
    }

    /// <summary>JOBOBJECT_EXTENDED_LIMIT_INFORMATION.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public long ProcessUserTime;
        public long JobUserTime;
        public uint Flags;
        public nuint MinimumWorkingSet;
        public nuint MaximumWorkingSet;
        public uint ActiveProcesses;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
        public IoCounters Io;
        public nuint ProcessMemory;
        public nuint JobMemory;
        public nuint PeakProcessMemory;
        public nuint PeakJobMemory;
    }

    /// <summary>JOBOBJECT_BASIC_PROCESS_ID_LIST.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessIds
    {
        public uint Assigned;
        public uint Count;
        public IdList List;
    }

    [System.Runtime.CompilerServices.InlineArray(1024)]
    private struct IdList
    {
        private nuint _first;
    }
}
