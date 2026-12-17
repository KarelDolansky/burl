using System.Diagnostics;
using Burl.Host.Editor;

namespace Burl.Host.Tests.Editor;

internal sealed class FakeSystemEnvironment(bool isWindows, Dictionary<string, string?>? variables = null) : ISystemEnvironment
{
    public Dictionary<string, string?> Variables { get; } = variables ?? [];

    public bool IsWindows { get; } = isWindows;

    public string? GetVariable(string name) => Variables.GetValueOrDefault(name);
}

/// <summary>Records the processes it would start.</summary>
internal sealed class RecordingStarter : IProcessStarter
{
    public List<ProcessStartInfo> Started { get; } = [];

    public Exception? Failure { get; set; }

    public void Start(ProcessStartInfo startInfo)
    {
        if (Failure is not null)
        {
            throw Failure;
        }

        Started.Add(startInfo);
    }
}

/// <summary>A temp directory with fake programs in the form the running OS starts: <c>name.exe</c> or an executable file.</summary>
internal sealed class EditorTestFiles : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("burl-editor-");

    public string Root => _root.FullName;

    public string CreateDirectory(string name) => Directory.CreateDirectory(Path.Combine(Root, name)).FullName;

    /// <summary>A program named <paramref name="name"/> that the running OS can start.</summary>
    public static string CreateProgram(string directory, string name)
    {
        var path = Path.Combine(directory, OperatingSystem.IsWindows() ? name + ".exe" : name);
        File.WriteAllText(path, "#!/bin/sh\n");
        MakeExecutable(path);
        return path;
    }

    public string CreateFile(string relativePath, string content = "text\n")
    {
        var path = Path.Combine(Root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public static void MakeExecutable(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserExecute);
        }
    }

    public static FakeSystemEnvironment PathEnvironment(params string[] pathDirectories) =>
        new(OperatingSystem.IsWindows(), new Dictionary<string, string?> { ["PATH"] = string.Join(Path.PathSeparator, pathDirectories) });

    public void Dispose() => _root.Delete(recursive: true);
}
