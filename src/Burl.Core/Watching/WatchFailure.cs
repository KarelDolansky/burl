using System.Globalization;

namespace Burl.Core.Watching;

public enum WatchFailureKind
{
    /// <summary>The inotify watch limit (<c>fs.inotify.max_user_watches</c>) is exhausted.</summary>
    WatchLimit,

    /// <summary>The inotify instance limit (<c>fs.inotify.max_user_instances</c>) is exhausted.</summary>
    InstanceLimit,

    /// <summary>Watching failed for another reason.</summary>
    Unavailable,
}

/// <summary>Why changes are no longer reported, and for a Linux limit, the setting that raises it.</summary>
/// <param name="Kind">The cause.</param>
/// <param name="Message">The error as the operating system reported it.</param>
/// <param name="Setting">The kernel setting for a limit; otherwise <see langword="null"/>.</param>
/// <param name="CurrentLimit">The setting's current value, when it could be read.</param>
/// <param name="SuggestedLimit">A value that is enough for large repositories.</param>
public sealed record WatchFailure(WatchFailureKind Kind, string Message, string? Setting, long? CurrentLimit, long? SuggestedLimit)
{
    private const int LinuxEnospc = 28;
    private const int LinuxEmfile = 24;
    private const string WatchesSetting = "fs.inotify.max_user_watches";
    private const string InstancesSetting = "fs.inotify.max_user_instances";

    /// <summary>Raises the limit until the next reboot.</summary>
    public string? Command => Setting is null ? null : $"sudo sysctl -w {Setting}={SuggestedLimit}";

    /// <summary>Keeps the raised limit across reboots.</summary>
    public string? PersistentCommand =>
        Setting is null ? null : $"echo {Setting}={SuggestedLimit} | sudo tee /etc/sysctl.d/60-burl-inotify.conf";

    /// <summary>
    /// Classifies an error of <see cref="FileSystemWatcher"/>. On Linux the runtime reports an exhausted inotify limit
    /// as an <see cref="IOException"/> whose HResult is the errno: ENOSPC for watches, EMFILE for instances.
    /// </summary>
    public static WatchFailure From(Exception exception, Func<string, string?> readSetting)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(readSetting);
        if (OperatingSystem.IsLinux() && exception is IOException)
        {
            switch (exception.HResult)
            {
                case LinuxEnospc:
                    return Limit(WatchFailureKind.WatchLimit, exception.Message, WatchesSetting, readSetting, 524_288);
                case LinuxEmfile:
                    return Limit(WatchFailureKind.InstanceLimit, exception.Message, InstancesSetting, readSetting, 1_024);
                default:
                    break;
            }
        }

        return new WatchFailure(WatchFailureKind.Unavailable, exception.Message, null, null, null);
    }

    /// <summary>Reads a kernel setting from <c>/proc/sys</c>; <see langword="null"/> when it cannot be read.</summary>
    public static string? ReadKernelSetting(string setting)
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

    private static WatchFailure Limit(WatchFailureKind kind, string message, string setting, Func<string, string?> readSetting, long recommended)
    {
        long? current = long.TryParse(readSetting(setting), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
        var suggested = Math.Max(recommended, (current ?? 0) * 2);
        return new WatchFailure(kind, message, setting, current, suggested);
    }
}
