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
        var known = new Dictionary<int, DateTime> { [process.Id] = process.StartTime };
        var opened = new List<Process>();
        try
        {
            Kill(process, entireTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            while (OpenNewDescendants(known) is { Count: > 0 } found)
            {
                opened.AddRange(found);
                foreach (var descendant in found)
                {
                    Kill(descendant, entireTree: false);
                }

                foreach (var descendant in found)
                {
                    await descendant.WaitForExitAsync(CancellationToken.None);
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
    /// Processes from a snapshot whose parent is a known process and which started after it, opened and added to
    /// <paramref name="known"/> with their start times. The caller keeps them open until it is done, so Windows cannot
    /// reuse their ids for unrelated processes.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static List<Process> OpenNewDescendants(Dictionary<int, DateTime> known)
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

        var added = new List<Process>();
        bool grew;
        do
        {
            grew = false;
            foreach (var (id, parentId) in entries)
            {
                if (!known.ContainsKey(id) && known.TryGetValue(parentId, out var parentStart) && TryOpen(id, parentStart) is { } child)
                {
                    known[id] = child.StartTime;
                    added.Add(child);
                    grew = true;
                }
            }
        }
        while (grew);

        return added;
    }

    private static Process? TryOpen(int id, DateTime notBefore)
    {
        Process? process = null;
        try
        {
            process = Process.GetProcessById(id);
            // Holds the handle until disposal, which keeps the id from being reused.
            _ = process.SafeHandle;
            if (process.StartTime >= notBefore)
            {
                return process;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            // Exited meanwhile, or not accessible.
        }

        process?.Dispose();
        return null;
    }

    private const uint SnapshotProcesses = 0x2;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);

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
