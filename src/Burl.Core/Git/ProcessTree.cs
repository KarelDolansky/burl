using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Burl.Core.Git;

/// <summary>
/// Stops a process together with its descendants and waits until all of them have exited. On Windows the
/// <c>git.exe</c> on PATH is a launcher that runs the real git as a child; waiting for the launcher alone would return
/// while the child still holds the repository directory open.
/// </summary>
internal static partial class ProcessTree
{
    public static async Task KillAsync(Process process)
    {
        if (!OperatingSystem.IsWindows())
        {
            Kill(process, entireTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            return;
        }

        // A launcher can start its child between a snapshot and its own death. Snapshots repeat until one finds no
        // new descendant: once every known process has exited, none of them can start another.
        var known = new Dictionary<int, long> { [process.Id] = CreationTime(process.SafeHandle) };
        var opened = new List<SafeProcessHandle>();
        try
        {
            Kill(process, entireTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            while (OpenNewDescendants(known) is { Count: > 0 } found)
            {
                opened.AddRange(found);
                foreach (var descendant in found)
                {
                    // Fails for a process that is already exiting; the wait below covers it either way.
                    TerminateProcess(descendant, KilledExitCode);
                }

                foreach (var descendant in found)
                {
                    await WaitForExitAsync(descendant);
                }
            }
        }
        finally
        {
            foreach (var descendant in opened)
            {
                descendant.Dispose();
            }
        }
    }

    public static void Kill(Process process, bool entireTree)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireTree);
            }
        }
        catch (InvalidOperationException)
        {
            // The process exited between the check and the kill.
        }
        catch (Win32Exception)
        {
            // The process is exiting and no longer accepts termination.
        }
    }

    /// <summary>
    /// Handles of the processes from a snapshot whose parent is a known process and which started after it, added to
    /// <paramref name="known"/> with their creation times. The caller keeps the handles open until it is done, so
    /// Windows cannot reuse their ids for unrelated processes.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static List<SafeProcessHandle> OpenNewDescendants(Dictionary<int, long> known)
    {
        var entries = new List<(int Id, int ParentId)>();
        using (var snapshot = CreateToolhelp32Snapshot(SnapshotProcesses, 0))
        {
            if (snapshot.IsInvalid)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            for (var found = Process32First(snapshot, ref entry); found; found = Process32Next(snapshot, ref entry))
            {
                entries.Add(((int)entry.ProcessId, (int)entry.ParentProcessId));
            }
        }

        var added = new List<SafeProcessHandle>();
        bool grew;
        do
        {
            grew = false;
            foreach (var (id, parentId) in entries)
            {
                if (!known.ContainsKey(id) && known.TryGetValue(parentId, out var parentCreated) && TryOpen(id, parentCreated) is (var child, var created))
                {
                    known[id] = created;
                    added.Add(child);
                    grew = true;
                }
            }
        }
        while (grew);

        return added;
    }

    /// <summary>
    /// Opens a process by id directly instead of through <see cref="Process.GetProcessById(int)"/>, which treats a
    /// process with an exit code as gone although it still holds its handles (also its working directory) until it
    /// has finished exiting.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static (SafeProcessHandle Handle, long Created)? TryOpen(int id, long notBefore)
    {
        var handle = OpenProcess(Synchronize | ProcessTerminate | ProcessQueryLimitedInformation, inheritHandle: false, (uint)id);
        if (handle.IsInvalid)
        {
            // Gone, or not accessible.
            handle.Dispose();
            return null;
        }

        var created = CreationTime(handle);
        if (created >= notBefore)
        {
            return (handle, created);
        }

        handle.Dispose();
        return null;
    }

    [SupportedOSPlatform("windows")]
    private static long CreationTime(SafeProcessHandle handle) =>
        GetProcessTimes(handle, out var created, out _, out _, out _)
            ? created
            : throw new Win32Exception(Marshal.GetLastPInvokeError());

    [SupportedOSPlatform("windows")]
    private static async Task WaitForExitAsync(SafeProcessHandle process)
    {
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var wait = new ProcessWaitHandle(process);
        var registration = ThreadPool.RegisterWaitForSingleObject(
            wait,
            static (state, _) => ((TaskCompletionSource)state!).SetResult(),
            exited,
            Timeout.Infinite,
            executeOnlyOnce: true);
        try
        {
            await exited.Task;
        }
        finally
        {
            registration.Unregister(null);
        }
    }

    /// <summary>Waits on a process handle that its owner keeps open and closes.</summary>
    private sealed class ProcessWaitHandle : WaitHandle
    {
        public ProcessWaitHandle(SafeProcessHandle process) =>
            SafeWaitHandle = new SafeWaitHandle(process.DangerousGetHandle(), ownsHandle: false);
    }

    private const int KilledExitCode = -1;
    private const uint Synchronize = 0x0010_0000;
    private const uint ProcessTerminate = 0x0001;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint SnapshotProcesses = 0x2;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateProcess(SafeProcessHandle process, int exitCode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(
        SafeProcessHandle process, out long creation, out long exit, out long kernel, out long user);

    [LibraryImport("kernel32.dll", EntryPoint = "Process32FirstW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32First(SafeFileHandle snapshot, ref ProcessEntry entry);

    [LibraryImport("kernel32.dll", EntryPoint = "Process32NextW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Process32Next(SafeFileHandle snapshot, ref ProcessEntry entry);

    /// <summary>PROCESSENTRY32W.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public nuint DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        public ExecutableName ExeFile;
    }

    /// <summary>WCHAR[MAX_PATH], as UTF-16 code units to keep the struct blittable.</summary>
    [InlineArray(260)]
    private struct ExecutableName
    {
        private ushort _first;
    }
}
