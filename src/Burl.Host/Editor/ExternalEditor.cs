using System.ComponentModel;
using System.Diagnostics;
using Burl.Core.Processes;

namespace Burl.Host.Editor;

/// <summary>Starts a process without waiting for it; replaced in tests.</summary>
public interface IProcessStarter
{
    void Start(ProcessStartInfo startInfo);
}

internal sealed class ProcessStarter : IProcessStarter
{
    public void Start(ProcessStartInfo startInfo)
    {
        using var process = Process.Start(startInfo);
    }
}

public enum EditorFailureKind
{
    /// <summary>No usable editor or terminal, or it could not be started.</summary>
    Unavailable,

    /// <summary>The system default application would run the file instead of opening it.</summary>
    Refused,
}

public sealed class EditorLaunchException(EditorFailureKind kind, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public EditorFailureKind Kind { get; } = kind;
}

/// <summary>Opens a working-tree file at a line in the resolved editor (plan 4.11).</summary>
public sealed class ExternalEditor(EditorResolver resolver, ISystemEnvironment environment, IProcessStarter starter)
{
    /// <summary>Extensions Windows runs rather than opens, in addition to <c>PATHEXT</c>.</summary>
    private static readonly string[] WindowsRunnableExtensions =
    [
        ".exe", ".com", ".bat", ".cmd", ".ps1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".msc", ".msi", ".msp",
        ".scr", ".pif", ".cpl", ".hta", ".lnk", ".url", ".reg", ".jar", ".application", ".appref-ms", ".appx", ".msix",
        ".library-ms", ".settingcontent-ms", ".scf", ".inf",
    ];

    /// <param name="settings">The user's editor settings.</param>
    /// <param name="workingTree">Working directory of the editor process.</param>
    /// <param name="file">Absolute path of an existing file inside the working tree.</param>
    /// <param name="line">1-based line; editors without line positioning ignore it.</param>
    /// <exception cref="EditorLaunchException">No usable editor, or the file would be run.</exception>
    public void Open(EditorSettings settings, string workingTree, string file, int line)
    {
        var editor = resolver.Resolve(settings);
        if (editor.Problem is { } problem)
        {
            throw new EditorLaunchException(EditorFailureKind.Unavailable, problem);
        }

        if (editor.Source == EditorSource.SystemDefault && IsRunnableFile(file))
        {
            throw new EditorLaunchException(
                EditorFailureKind.Refused,
                $"'{Path.GetFileName(file)}' is a program or shortcut; the system default application would run it. Set an external editor to open it.");
        }

        var startInfo = Build(settings, editor, file, Math.Max(1, line));
        startInfo.WorkingDirectory = workingTree;
        try
        {
            starter.Start(startInfo);
        }
        catch (Win32Exception e)
        {
            throw new EditorLaunchException(EditorFailureKind.Unavailable, $"{editor.Name} could not be started: {e.Message}", e);
        }
    }

    private ProcessStartInfo Build(EditorSettings settings, ResolvedEditor editor, string file, int line)
    {
        if (editor.Command is not { } command)
        {
            return new ProcessStartInfo(file) { UseShellExecute = true };
        }

        var arguments = command.ExpandArguments(file, line);
        if (!editor.IsTerminal)
        {
            return Direct(command.Executable, arguments);
        }

        var terminal = resolver.ResolveTerminal(settings);
        if (terminal.Problem is { } problem)
        {
            throw new EditorLaunchException(EditorFailureKind.Unavailable, problem);
        }

        if (terminal.Command is { } terminalCommand)
        {
            return Direct(terminalCommand.Executable, terminalCommand.ExpandCommand(command.Executable, arguments));
        }

        // Windows: started through the shell, a console program gets its own window of the default terminal.
        var console = Direct(command.Executable, arguments);
        console.UseShellExecute = true;
        return console;
    }

    private static ProcessStartInfo Direct(string executable, IReadOnlyList<string> arguments)
    {
        var startInfo = new ProcessStartInfo(executable) { UseShellExecute = false };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    /// <summary>The file, or the final target of a link, is something the default application would run.</summary>
    private bool IsRunnableFile(string file)
    {
        var info = new FileInfo(file);
        var target = info.LinkTarget is null ? null : info.ResolveLinkTarget(returnFinalTarget: true)?.FullName;
        return IsRunnablePath(file) || (target is not null && IsRunnablePath(target));
    }

    private bool IsRunnablePath(string path)
    {
        var extension = Path.GetExtension(path);
        if (environment.IsWindows)
        {
            var pathExt = (environment.GetVariable("PATHEXT") ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries);
            return WindowsRunnableExtensions.Concat(pathExt).Contains(extension, StringComparer.OrdinalIgnoreCase);
        }

        if (extension.Equals(".desktop", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        const UnixFileMode Execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        return !OperatingSystem.IsWindows() && File.Exists(path) && (File.GetUnixFileMode(path) & Execute) != 0;
    }
}
