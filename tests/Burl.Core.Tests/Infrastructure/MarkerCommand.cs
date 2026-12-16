namespace Burl.Core.Tests.Infrastructure;

/// <summary>A shell command that git may run (external diff, filter, fsmonitor); it creates a marker file when run.</summary>
internal sealed class MarkerCommand : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("burl-marker-");

    public string MarkerPath => Path.Combine(_directory.FullName, "marker");

    public bool WasRun => File.Exists(MarkerPath);

    /// <summary>For git's shell (sh, also on Windows): forward slashes, single-quoted.</summary>
    public string ShellCommand => $"echo run >> '{MarkerPath.Replace('\\', '/')}'";

    public void Dispose() => _directory.Delete(recursive: true);
}
