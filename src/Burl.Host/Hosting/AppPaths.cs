namespace Burl.Host.Hosting;

/// <summary>Per-user directories of the application.</summary>
internal sealed class AppPaths
{
    public const string StateDirectoryKey = "Burl:Paths:StateDirectory";

    private AppPaths(string stateDirectory)
    {
        StateDirectory = stateDirectory;
    }

    /// <summary>Machine-local state: logs and caches (%LOCALAPPDATA%\Burl, $XDG_STATE_HOME/burl).</summary>
    public string StateDirectory { get; }

    public string LogDirectory => Path.Combine(StateDirectory, "logs");

    /// <summary>Resolves the directories; <see cref="StateDirectoryKey"/> overrides the OS default.</summary>
    public static AppPaths FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var configured = configuration[StateDirectoryKey];
        return new AppPaths(string.IsNullOrWhiteSpace(configured) ? DefaultStateDirectory() : Path.GetFullPath(configured));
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
