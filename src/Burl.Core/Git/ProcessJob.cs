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
    /// it is disposed or Burl ends. None may leave it either, because the shell of Git for Windows starts every program
    /// outside of a job that allows it.
    /// </summary>
    /// <returns><see langword="null"/> when Windows refuses, for example because the process has already exited.</returns>
    public static ProcessJob? TryHold(Process process)
    {
        var job = CreateJobObject(0, 0);
        if (job.IsInvalid || !AssignProcessToJobObject(job, process.SafeHandle))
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

    /// <summary>
    /// The programs that have not exited yet. The list that Windows has of a job is without those that are just exiting,
    /// although they still hold their files and their working directory.
    /// </summary>
    private List<SafeProcessHandle> OpenProcesses()
    {
        var opened = new List<SafeProcessHandle>();
        foreach (var (id, _) in ProcessTree.Snapshot())
        {
            var process = ProcessTree.Open(id);
            if (!process.IsInvalid && IsProcessInJob(process, _job, out var isInJob) && isInJob && !ProcessTree.HasExited(process))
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

    private const int BasicAndIoAccountingInformation = 8;

    [LibraryImport("kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true)]
    private static partial SafeFileHandle CreateJobObject(nint attributes, nint name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryInformationJobObject(SafeFileHandle job, int kind, out Accounting accounting, uint size, nint returned);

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
}
