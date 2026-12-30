using Burl.Core.Storage;

namespace Burl.Host.Hosting;

/// <summary>Per-user directories of the application.</summary>
internal sealed class AppPaths
{
    public const string StateDirectoryKey = "Burl:Paths:StateDirectory";

    public const string ConfigDirectoryKey = "Burl:Paths:ConfigDirectory";

    private AppPaths(string stateDirectory, string configDirectory)
    {
        StateDirectory = stateDirectory;
        ConfigDirectory = configDirectory;
    }

    /// <summary>Machine-local state: logs and caches (%LOCALAPPDATA%\Burl, $XDG_STATE_HOME/burl).</summary>
    public string StateDirectory { get; }

    /// <summary>User settings, such as trusted repositories (%APPDATA%\Burl, $XDG_CONFIG_HOME/burl).</summary>
    public string ConfigDirectory { get; }

    public string LogDirectory => Path.Combine(StateDirectory, "logs");

    public string TrustStoreFile => Path.Combine(ConfigDirectory, "trusted-repositories.json");

    public string SettingsFile => Path.Combine(ConfigDirectory, "settings.json");

    /// <summary>The sample file the settings open to test the external editor.</summary>
    public string EditorTestFile => Path.Combine(StateDirectory, "editor-test", "Burl editor test.txt");

    /// <summary>Copies of discarded files, kept for undo.</summary>
    public string DiscardBackupDirectory => Path.Combine(StateDirectory, "discarded");

    /// <summary>The damaged files of repaired repositories, kept for a while.</summary>
    public string RepairDirectory => Path.Combine(StateDirectory, "repairs");

    /// <summary>The config files of git from before the changes of settings, kept for a while.</summary>
    public string GitSettingsDirectory => Path.Combine(StateDirectory, "git-settings");

    /// <summary>The commit messages being written, one file per working tree.</summary>
    public string CommitDraftDirectory => Path.Combine(StateDirectory, "commit-drafts");

    /// <summary>Window placement and open tabs, restored at the next start.</summary>
    public string AppStateFile => Path.Combine(StateDirectory, "app-state.json");

    /// <summary>Private directory of the single-instance lock and, outside Windows, its socket.</summary>
    public string InstanceDirectory => Path.Combine(StateDirectory, "instance");

    public string InstanceLockFile => Path.Combine(InstanceDirectory, "instance.lock");

    /// <summary>Resolves the directories; <see cref="StateDirectoryKey"/> and <see cref="ConfigDirectoryKey"/> override the defaults.</summary>
    /// <param name="configuration">The application's configuration.</param>
    /// <param name="temporary">
    /// Holds the default directories in place of the operating system's ones: a run for testing neither depends on the
    /// user's settings nor changes them.
    /// </param>
    public static AppPaths FromConfiguration(IConfiguration configuration, SessionTempDirectory? temporary = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var state = configuration[StateDirectoryKey];
        var config = configuration[ConfigDirectoryKey];
        return new AppPaths(
            string.IsNullOrWhiteSpace(state) ? temporary?.CreateScratch().Path ?? DefaultStateDirectory() : Path.GetFullPath(state),
            string.IsNullOrWhiteSpace(config) ? temporary?.CreateScratch().Path ?? DefaultConfigDirectory() : Path.GetFullPath(config));
    }

    private static string DefaultConfigDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Burl");
        }

        var xdgConfig = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        var root = Path.IsPathFullyQualified(xdgConfig ?? string.Empty)
            ? xdgConfig!
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return Path.Combine(root, "burl");
    }

    private static string DefaultStateDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Burl");
        }

        var xdgState = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
        var root = Path.IsPathFullyQualified(xdgState ?? string.Empty)
            ? xdgState!
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "state");
        return Path.Combine(root, "burl");
    }
}
