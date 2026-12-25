using Burl.Core.Processes;
using Microsoft.Extensions.Options;

namespace Burl.Core.Git;

/// <summary>
/// The configured git, found by its absolute path like every program Burl starts. The <c>git.exe</c> that Git for Windows
/// puts on <c>PATH</c> is a launcher: it adds the directories of git's own tools to the environment and starts the real git
/// as a second process. The real git adds them itself when <c>MSYSTEM</c> is not set, so Burl starts it directly. An
/// installation that is not on <c>PATH</c> is found as well: the installer can leave it out ("Use Git from Git Bash
/// only"), and a program that ran during the installation does not see the new <c>PATH</c>.
/// </summary>
public sealed class GitProgram(IOptions<GitOptions> options, ISystemEnvironment environment, ExecutableLocator locator)
{
    /// <summary>Set by the launcher and by the shells of Git for Windows, whose <c>PATH</c> has the directories already.</summary>
    public const string EnvironmentIsSetVariable = "MSYSTEM";

    /// <summary>Directories of the real git, in the order the launchers of the releases prefer.</summary>
    private static readonly string[] Systems = ["clangarm64", "ucrt64", "mingw64", "mingw32"];

    /// <summary>Where the installer of Git for Windows puts git, for all users and for one.</summary>
    private static readonly string[] Installations =
    [
        @"%ProgramFiles%\Git\cmd\git.exe",
        @"%LOCALAPPDATA%\Programs\Git\cmd\git.exe",
        @"%ProgramFiles(x86)%\Git\cmd\git.exe",
    ];

    private Located? _last;

    /// <param name="Path">Absolute path of the program to start.</param>
    /// <param name="IsBehindLauncher">Started directly, so it has to set up its environment itself.</param>
    public sealed record Located(string Path, bool IsBehindLauncher);

    /// <summary>The program; the last one while it exists, because looking through <c>PATH</c> takes longer.</summary>
    /// <returns><see langword="null"/> when git is not installed.</returns>
    public Located? Locate()
    {
        if (_last is { } last && File.Exists(last.Path))
        {
            return last;
        }

        return _last = Find() is { } found ? BehindLauncher(found) ?? new Located(found, IsBehindLauncher: false) : null;
    }

    private string? Find()
    {
        var program = options.Value.ExecutablePath;
        return locator.Locate(program)
            ?? (environment.IsWindows && program == GitOptions.DefaultExecutable
                ? locator.FindFirst(Installations.Select(location => location.Replace('\\', Path.DirectorySeparatorChar)))
                : null);
    }

    /// <summary>The real git of an installation whose launcher is <c>cmd\git.exe</c> or <c>bin\git.exe</c>.</summary>
    private Located? BehindLauncher(string found)
    {
        if (!environment.IsWindows
            || !Path.GetFileName(found).Equals("git.exe", StringComparison.OrdinalIgnoreCase)
            || Path.GetDirectoryName(Path.GetDirectoryName(found)) is not { } installation)
        {
            return null;
        }

        return Systems.Select(system => Path.Combine(installation, system, "bin", "git.exe")).FirstOrDefault(File.Exists) is { } git
            ? new Located(git, IsBehindLauncher: true)
            : null;
    }
}
