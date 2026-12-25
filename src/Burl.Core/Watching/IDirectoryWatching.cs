namespace Burl.Core.Watching;

/// <summary>The file-system events of the operating system and the limits it sets for them; replaced in tests.</summary>
public interface IDirectoryWatching
{
    /// <summary>A watcher of <paramref name="directory"/> that raises no events yet.</summary>
    FileSystemWatcher Create(string directory);

    /// <summary>The value of a kernel setting, such as <c>fs.inotify.max_user_watches</c>; <see langword="null"/> when it cannot be read.</summary>
    string? ReadKernelSetting(string setting);
}

public sealed class SystemDirectoryWatching : IDirectoryWatching
{
    public FileSystemWatcher Create(string directory) => new(directory);

    public string? ReadKernelSetting(string setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        try
        {
            return File.ReadAllText("/proc/sys/" + setting.Replace('.', '/')).Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
