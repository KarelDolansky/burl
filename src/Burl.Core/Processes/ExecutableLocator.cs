using System.Text.RegularExpressions;

namespace Burl.Core.Processes;

/// <summary>
/// Finds executables by absolute path only. Relative <c>PATH</c> entries are skipped: Burl's current directory is
/// often a repository, whose files must never be run. On Windows only <c>.exe</c> and <c>.com</c> files count,
/// because a batch file passes its arguments through <c>cmd.exe</c>, which cannot carry arbitrary file names safely.
/// </summary>
public sealed partial class ExecutableLocator(ISystemEnvironment environment)
{
    private static readonly string[] WindowsExtensions = [".exe", ".com"];

    /// <summary>
    /// The program of a setting: a full path as it is, a bare name from <c>PATH</c>. A relative path names no program,
    /// because it would depend on the current directory.
    /// </summary>
    public string? Locate(string program)
    {
        ArgumentException.ThrowIfNullOrEmpty(program);
        if (Path.IsPathFullyQualified(program))
        {
            return program;
        }

        return program.AsSpan().IndexOfAny('/', '\\') < 0 ? FindOnPath(program) : null;
    }

    /// <returns>The absolute path of the first match on <c>PATH</c>, or <see langword="null"/>.</returns>
    public string? FindOnPath(string name)
    {
        var separator = environment.IsWindows ? ';' : ':';
        foreach (var directory in (environment.GetVariable("PATH") ?? string.Empty).Split(separator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Path.IsPathFullyQualified(directory))
            {
                continue;
            }

            foreach (var candidate in Candidates(Path.Combine(directory, name)))
            {
                if (IsRunnable(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    /// <summary>The first of <paramref name="locations"/> that exists, after expanding <c>%VARIABLE%</c> references.</summary>
    public string? FindFirst(IEnumerable<string> locations) =>
        locations.Select(Expand).FirstOrDefault(location => location is not null && Path.IsPathFullyQualified(location) && IsRunnable(location));

    /// <summary>A file that can be started directly: executable on Unix, an <c>.exe</c> or <c>.com</c> on Windows.</summary>
    public bool IsRunnable(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        if (environment.IsWindows)
        {
            return WindowsExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
        }

        const UnixFileMode Execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        return !OperatingSystem.IsWindows() && (File.GetUnixFileMode(path) & Execute) != 0;
    }

    private IEnumerable<string> Candidates(string path) =>
        environment.IsWindows && !Path.HasExtension(path)
            ? WindowsExtensions.Select(extension => path + extension)
            : [path];

    /// <returns><see langword="null"/> when a referenced variable is not set.</returns>
    private string? Expand(string location)
    {
        var missing = false;
        var expanded = Variable().Replace(location, match =>
        {
            var value = environment.GetVariable(match.Groups[1].Value);
            missing |= string.IsNullOrEmpty(value);
            return value ?? string.Empty;
        });
        return missing ? null : expanded;
    }

    [GeneratedRegex("%([A-Za-z_][A-Za-z0-9_()]*)%")]
    private static partial Regex Variable();
}
