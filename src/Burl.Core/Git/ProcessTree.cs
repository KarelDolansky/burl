using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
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
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(25);

    /// <summary>Whether <c>/proc</c> lists the children of a process (<c>CONFIG_PROC_CHILDREN</c>).</summary>
    private static readonly bool ListsChildren = File.Exists($"/proc/{Environment.ProcessId}/task/{Environment.ProcessId}/children");

    /// <summary>
    /// Asks the processes to end (SIGTERM), on which git removes its lock and temporary files, and kills those that
    /// still run after <paramref name="grace"/>. Windows has no such request for a process without a console, so there
    /// they are killed at once.
    /// </summary>
    public static async Task StopAsync(Process process, TimeSpan grace)
    {
        if (!OperatingSystem.IsLinux())
        {
            await KillAsync(process);
            return;
        }

        var started = Stopwatch.GetTimestamp();
        var running = RunningProcesses();
        if (running.TryGetValue(process.Id, out var root))
        {
            var known = new Dictionary<int, long> { [process.Id] = root.Started };
            AddDescendants(known, running);
            Signal(known.Keys, SignalTerminate);
            while (true)
            {
                await Task.Delay(PollInterval);
                running = RunningProcesses();
                AddDescendants(known, running);
                var left = known.Where(entry => running.TryGetValue(entry.Key, out var found) && found.Started == entry.Value).Select(entry => entry.Key).ToList();
                if (left.Count == 0)
                {
                    break;
                }

                if (Stopwatch.GetElapsedTime(started) >= grace)
                {
                    Signal(left, SignalKill);
                }
            }
        }

        await WaitForExitAsync(process, CancellationToken.None);
    }

    /// <summary>
    /// Kills the processes. <see cref="Process.Kill(bool)"/> looks for descendants among all processes of the computer,
    /// at 100 ms of processor time and more for each call, so it serves only where nothing cheaper finds them.
    /// </summary>
    public static async Task KillAsync(Process process)
    {
        if (!OperatingSystem.IsWindows())
        {
            if (OperatingSystem.IsLinux() && ListsChildren && !process.HasExited)
            {
                StopAndKillDescendants(process.Id);
                Kill(process, entireProcessTree: false);
            }
            else
            {
                Kill(process, entireProcessTree: true);
            }

            await WaitForExitAsync(process, CancellationToken.None);
            return;
        }

        // A launcher can start its child between a snapshot and its own death. Snapshots repeat until one finds no
        // new descendant: once every known process has exited, none of them can start another.
        var known = Known(process);
        var opened = new List<SafeProcessHandle>();
        try
        {
            Kill(process, entireProcessTree: false);
            await WaitForExitAsync(process, CancellationToken.None);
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
                    await WaitForExitAsync(descendant, CancellationToken.None);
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

    /// <summary>
    /// Numbers that change whenever the process or one of its descendants starts, ends or uses the processor: the processes
    /// and the processor time that each has used.
    /// </summary>
    /// <exception cref="Win32Exception">Windows does not tell.</exception>
    public static long[] Work(Process process)
    {
        if (OperatingSystem.IsLinux())
        {
            var running = RunningProcesses();
            var known = new Dictionary<int, long>();
            if (running.TryGetValue(process.Id, out var root))
            {
                known[process.Id] = root.Started;
                AddDescendants(known, running);
            }

            return [.. known.Keys.Order().SelectMany(id => (long[])[id, running[id].ProcessorTime])];
        }

        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        var descendants = OpenNewDescendants(Known(process));
        try
        {
            return [.. descendants.Prepend(process.SafeHandle).Select(Times).Order().SelectMany(times => (long[])[times.Created, times.ProcessorTime])];
        }
        finally
        {
            foreach (var descendant in descendants)
            {
                descendant.Dispose();
            }
        }
    }

    /// <summary>
    /// Waits until the process has exited and no longer uses its working directory. On Windows
    /// <see cref="Process.WaitForExitAsync"/> returns as soon as there is an exit code, which is before the process has
    /// closed its handles; the process handle is signalled after that.
    /// </summary>
    public static async Task WaitForExitAsync(Process process, CancellationToken cancellationToken)
    {
        await process.WaitForExitAsync(cancellationToken);
        if (OperatingSystem.IsWindows())
        {
            await WaitForExitAsync(process.SafeHandle, cancellationToken);
        }
    }

    private static void Kill(Process process, bool entireProcessTree)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree);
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
    /// Stops a process and kills its descendants. A stopped process starts no other and keeps the ids of its children
    /// that end, so an id from the list cannot name an unrelated process.
    /// </summary>
    [SupportedOSPlatform("linux")]
    private static void StopAndKillDescendants(int id)
    {
        _ = SendSignal(id, SignalStop);

        // The signal is on its way when the call returns; the list is complete once it stays the same.
        var children = ChildrenOf(id);
        for (var again = ChildrenOf(id); !again.SequenceEqual(children); again = ChildrenOf(id))
        {
            children = again;
        }

        foreach (var child in children)
        {
            StopAndKillDescendants(child);
            _ = SendSignal(child, SignalKill);
        }
    }

    [SupportedOSPlatform("linux")]
    private static List<int> ChildrenOf(int id)
    {
        var children = new List<int>();
        try
        {
            foreach (var thread in Directory.EnumerateDirectories($"/proc/{id}/task"))
            {
                var ids = File.ReadAllText(Path.Combine(thread, "children")).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                children.AddRange(ids.Select(child => int.Parse(child, CultureInfo.InvariantCulture)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The process or one of its threads exited meanwhile.
        }

        return children;
    }

    [SupportedOSPlatform("linux")]
    private static void Signal(IEnumerable<int> processes, int signal)
    {
        foreach (var id in processes)
        {
            // Fails for a process that has exited meanwhile.
            _ = SendSignal(id, signal);
        }
    }

    /// <summary>Adds the running descendants of the known processes, with their start times.</summary>
    private static void AddDescendants(Dictionary<int, long> known, Dictionary<int, RunningProcess> running)
    {
        bool grew;
        do
        {
            grew = false;
            foreach (var (id, found) in running)
            {
                if (!known.ContainsKey(id) && known.TryGetValue(found.ParentId, out var parentStarted) && running.TryGetValue(found.ParentId, out var parent) && parent.Started == parentStarted)
                {
                    known[id] = found.Started;
                    grew = true;
                }
            }
        }
        while (grew);
    }

    /// <summary>
    /// The processes in <c>/proc</c> that have not exited. An id together with its start time names one process, also
    /// when the id is used again.
    /// </summary>
    [SupportedOSPlatform("linux")]
    private static Dictionary<int, RunningProcess> RunningProcesses()
    {
        var running = new Dictionary<int, RunningProcess>();
        foreach (var directory in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(directory), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            {
                continue;
            }

            string stat;
            try
            {
                stat = File.ReadAllText(Path.Combine(directory, "stat"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The process exited meanwhile, or is hidden from this user.
                continue;
            }

            // The name in parentheses may contain spaces and parentheses; the fields after it do not (proc_pid_stat(5)).
            var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
            if (fields[0] is not ("Z" or "X"))
            {
                running[id] = new RunningProcess(
                    int.Parse(fields[1], CultureInfo.InvariantCulture),
                    long.Parse(fields[19], CultureInfo.InvariantCulture),
                    fields[11..15].Sum(ticks => long.Parse(ticks, CultureInfo.InvariantCulture)));
            }
        }

        return running;
    }

    /// <summary>A process of <c>/proc</c>.</summary>
    /// <param name="ParentId">Id of the process that started it, or of the one that took it over.</param>
    /// <param name="Started">Clock ticks from the start of the system.</param>
    /// <param name="ProcessorTime">Clock ticks used by the process and by its children that have ended.</param>
    private readonly record struct RunningProcess(int ParentId, long Started, long ProcessorTime);

    /// <summary>The process alone, for <see cref="OpenNewDescendants"/>.</summary>
    [SupportedOSPlatform("windows")]
    internal static Dictionary<int, long> Known(Process process) => new() { [process.Id] = Times(process.SafeHandle).Created };

    /// <summary>
    /// Handles of the processes from a snapshot whose parent is a known process and which started after it, added to
    /// <paramref name="known"/> with their creation times. The caller keeps the handles open until it is done, so
    /// Windows cannot reuse their ids for unrelated processes.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal static List<SafeProcessHandle> OpenNewDescendants(Dictionary<int, long> known)
    {
        var entries = Snapshot();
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

    /// <summary>All processes of the computer.</summary>
    [SupportedOSPlatform("windows")]
    internal static List<(int Id, int ParentId)> Snapshot()
    {
        using var snapshot = CreateToolhelp32Snapshot(SnapshotProcesses, 0);
        if (snapshot.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        var entries = new List<(int Id, int ParentId)>();
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        for (var found = Process32First(snapshot, ref entry); found; found = Process32Next(snapshot, ref entry))
        {
            entries.Add(((int)entry.ProcessId, (int)entry.ParentProcessId));
        }

        return entries;
    }

    /// <summary>A handle to look at a process, wait for it, stop it and put it into a job; an invalid one when it is gone or not accessible.</summary>
    [SupportedOSPlatform("windows")]
    internal static SafeProcessHandle Open(int id) =>
        OpenProcess(Synchronize | ProcessTerminate | ProcessSetQuota | ProcessQueryInformation, inheritHandle: false, (uint)id);

    /// <summary>
    /// Opens a process by id directly instead of through <see cref="Process.GetProcessById(int)"/>, which treats a
    /// process with an exit code as gone although it still holds its handles (also its working directory) until it
    /// has finished exiting.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static (SafeProcessHandle Handle, long Created)? TryOpen(int id, long notBefore)
    {
        var handle = Open(id);
        if (handle.IsInvalid)
        {
            // Gone, or not accessible.
            handle.Dispose();
            return null;
        }

        var created = Times(handle).Created;
        if (created >= notBefore)
        {
            return (handle, created);
        }

        handle.Dispose();
        return null;
    }

    [SupportedOSPlatform("windows")]
    private static (long Created, long ProcessorTime) Times(SafeProcessHandle handle) =>
        GetProcessTimes(handle, out var created, out _, out var kernel, out var user)
            ? (created, kernel + user)
            : throw new Win32Exception(Marshal.GetLastPInvokeError());

    [SupportedOSPlatform("windows")]
    internal static async Task WaitForExitAsync(SafeProcessHandle process, CancellationToken cancellationToken)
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
            await exited.Task.WaitAsync(cancellationToken);
        }
        finally
        {
            registration.Unregister(null);
        }
    }

    /// <summary>Whether the process has also closed its files, which it does after it has an exit code.</summary>
    [SupportedOSPlatform("windows")]
    internal static bool HasExited(SafeProcessHandle process)
    {
        using var wait = new ProcessWaitHandle(process);
        return wait.WaitOne(0);
    }

    /// <summary>Waits on a process handle that its owner keeps open and closes.</summary>
    private sealed class ProcessWaitHandle : WaitHandle
    {
        public ProcessWaitHandle(SafeProcessHandle process) =>
            SafeWaitHandle = new SafeWaitHandle(process.DangerousGetHandle(), ownsHandle: false);
    }

    private const int SignalKill = 9;
    private const int SignalTerminate = 15;
    private const int SignalStop = 19;

    [LibraryImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static partial int SendSignal(int processId, int signal);

    internal const int KilledExitCode = -1;
    private const uint Synchronize = 0x0010_0000;
    private const uint ProcessTerminate = 0x0001;
    private const uint ProcessSetQuota = 0x0100;
    private const uint ProcessQueryInformation = 0x0400;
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
