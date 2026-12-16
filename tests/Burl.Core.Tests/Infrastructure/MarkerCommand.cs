namespace Burl.Core.Tests.Infrastructure;

/// <summary>
/// A script that git may run (external diff, filter, fsmonitor hook, gpg); it appends a line to a marker file when
/// run. Without arguments it copies stdin to stdout, as a clean filter must.
/// </summary>
internal sealed class MarkerCommand : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("burl-marker-");

    public MarkerCommand()
    {
        var script = Path.Combine(_directory.FullName, "marker.sh");
        File.WriteAllText(script, $"#!/bin/sh\necho \"$0 $*\" >> '{ForShell(MarkerPath)}'\nif [ $# -eq 0 ]; then cat; fi\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        ScriptPath = ForShell(script);
    }

    public string MarkerPath => Path.Combine(_directory.FullName, "marker");

    public bool WasRun => File.Exists(MarkerPath);

    public string Log => WasRun ? File.ReadAllText(MarkerPath) : string.Empty;

    /// <summary>For settings git executes directly (gpg.program): the script path with forward slashes.</summary>
    public string ScriptPath { get; }

    /// <summary>For settings git runs through its shell (sh, also on Windows): the quoted script path.</summary>
    public string ShellCommand => $"'{ScriptPath}'";

    public void Dispose() => _directory.Delete(recursive: true);

    private static string ForShell(string path) => path.Replace('\\', '/');
}
