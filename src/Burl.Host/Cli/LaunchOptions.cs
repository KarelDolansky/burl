namespace Burl.Host.Cli;

/// <summary>Validated command-line options of one launch.</summary>
/// <param name="Browser">Open the default browser instead of the native window.</param>
/// <param name="Port">Fixed port for Kestrel; <c>null</c> picks a random free port.</param>
/// <param name="SmokeTest">Open the UI, wait for the frontend's ready signal, then exit.</param>
/// <param name="Path">Absolute path or remote location given on the command line; <c>null</c> when none was given.</param>
/// <param name="PrintStartUrl">Browser mode without opening a browser: print the start URL (automated UI tests).</param>
/// <param name="Diff"><c>burl diff</c>: the Changes view of the repository in the current directory.</param>
/// <param name="Log"><c>burl log</c>: the History view of the repository in the current directory.</param>
/// <param name="Show"><c>burl show</c>: one commit in the History view of the repository in the current directory.</param>
/// <param name="Blame"><c>burl blame</c>: a file of the repository in the current directory, annotated.</param>
/// <param name="Difftool"><c>burl difftool</c>: two files in a window of their own, until it is closed.</param>
public sealed record LaunchOptions(
    bool Browser,
    int? Port,
    bool SmokeTest,
    string? Path = null,
    bool PrintStartUrl = false,
    DiffCommand? Diff = null,
    LogCommand? Log = null,
    ShowCommand? Show = null,
    BlameCommand? Blame = null,
    DifftoolCommand? Difftool = null)
{
    /// <summary>The launch works on its own beside a running instance: it neither forwards to it nor changes the user's files.</summary>
    public bool IsStandalone => SmokeTest || Difftool is not null;

    /// <summary>A command whose revisions and files git checks before anything is shown.</summary>
    public bool NeedsGit => Diff is not null || Log is not null || Show is not null || Blame is not null;
}
