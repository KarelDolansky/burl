using Burl.Core.Git;
using Burl.Core.Processes;

namespace Burl.Core.GitSettings;

/// <summary>Finds the file that <c>git config --global</c> writes, by the rules of git.</summary>
internal static class UserConfigFile
{
    private static readonly GitVersion KnowsVariable = new(2, 32, 0);

    /// <returns>A full path; the file need not exist. <see langword="null"/> when git has no home directory.</returns>
    public static string? Find(ISystemEnvironment environment, GitVersion version)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(version);
        if (version >= KnowsVariable && environment.GetVariable("GIT_CONFIG_GLOBAL") is { Length: > 0 } chosen)
        {
            return Path.IsPathFullyQualified(chosen) ? chosen : null;
        }

        if (HomeOf(environment) is not { } home)
        {
            return null;
        }

        var own = Path.Combine(home, ".gitconfig");
        var shared = SharedOf(environment, home);
        return !File.Exists(own) && File.Exists(shared) ? shared : own;
    }

    /// <summary>The file in the config directory. Git for Windows prefers that of the applications when it is there.</summary>
    private static string SharedOf(ISystemEnvironment environment, string home)
    {
        if (environment.GetVariable("XDG_CONFIG_HOME") is { Length: > 0 } configured)
        {
            return Path.Combine(configured, "git", "config");
        }

        return environment.IsWindows
            && environment.GetVariable("APPDATA") is { Length: > 0 } applications
            && Path.Combine(applications, "Git", "config") is var file
            && File.Exists(file)
                ? file
                : Path.Combine(home, ".config", "git", "config");
    }

    /// <summary>The home directory of git. On Windows git sets <c>HOME</c> itself when it is missing.</summary>
    public static string? HomeOf(ISystemEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        if (environment.GetVariable("HOME") is { Length: > 0 } home)
        {
            return Path.IsPathFullyQualified(home) ? home : null;
        }

        if (!environment.IsWindows)
        {
            return null;
        }

        if (environment.GetVariable("HOMEDRIVE") is { Length: > 0 } drive
            && $"{drive}{environment.GetVariable("HOMEPATH")}" is var share
            && Path.IsPathFullyQualified(share)
            && !IsSystemDirectory(share, environment)
            && Directory.Exists(share))
        {
            return share;
        }

        return environment.GetVariable("USERPROFILE") is { Length: > 0 } profile && Path.IsPathFullyQualified(profile) ? profile : null;
    }

    /// <summary>Services have it as their home, and git does not take it.</summary>
    private static bool IsSystemDirectory(string directory, ISystemEnvironment environment) =>
        environment.GetVariable("SystemRoot") is { Length: > 0 } root
        && string.Equals(Path.TrimEndingDirectorySeparator(directory), Path.Combine(root, "system32"), StringComparison.OrdinalIgnoreCase);
}
