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
        var descendants = OperatingSystem.IsWindows() ? OpenDescendants(process) : [];
        try
        {
            Kill(process, entireTree: true);
            foreach (var descendant in descendants)
            {
                Kill(descendant, entireTree: false);
            }

            await process.WaitForExitAsync(CancellationToken.None);
            foreach (var descendant in descendants)
            {
                await descendant.WaitForExitAsync(CancellationToken.None);
            }
        }
        finally
        {
            foreach (var descendant in descendants)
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
    /// Descendants from a process snapshot. A process whose parent id matches but which started before the parent
    /// is unrelated: Windows reuses process ids.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static List<Process> OpenDescendants(Process root)
    {
        var children = new Dictionary<int, List<int>>();
        using (var snapshot = CreateToolhelp32Snapshot(SnapshotProcesses, 0))
        {
            if (snapshot.IsInvalid)
            {
                return [];
            }

            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            for (var found = Process32First(snapshot, ref entry); found; found = Process32Next(snapshot, ref entry))
            {
                var parent = (int)entry.ParentProcessId;
                if (!children.TryGetValue(parent, out var list))
                {
                    children[parent] = list = [];
                }

                list.Add((int)entry.ProcessId);
            }
        }

        var descendants = new List<Process>();
        var pending = new Queue<(int Id, DateTime NotBefore)>();
        pending.Enqueue((root.Id, root.StartTime));
        while (pending.TryDequeue(out var current))
        {
            foreach (var childId in children.GetValueOrDefault(current.Id) ?? [])
            {
                if (TryOpen(childId, current.NotBefore) is { } child)
                {
                    descendants.Add(child);
                    pending.Enqueue((childId, child.StartTime));
                }
            }
        }

        return descendants;
    }

    private static Process? TryOpen(int id, DateTime notBefore)
    {
        Process? process = null;
        try
        {
            process = Process.GetProcessById(id);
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
