using Burl.Host.Cli;
using Burl.Host.Hosting;

namespace Burl.Host.Instance;

internal enum InstanceRole
{
    /// <summary>Takes no part: the smoke test, <c>burl difftool</c>, an inaccessible lock, or before <see cref="SingleInstance.Claim"/>.</summary>
    Standalone,

    /// <summary>Holds the lock and serves the instance socket.</summary>
    Primary,

    /// <summary>Another process holds the lock: this launch is forwarded to it.</summary>
    Secondary,
}

/// <summary>
/// Decides whether this process is the running instance. The lock is an exclusively opened file in the private
/// instance directory; the operating system releases it when the process ends, also after a crash.
/// </summary>
internal sealed partial class SingleInstance(AppPaths paths, LaunchOptions options, ILogger<SingleInstance> logger) : IDisposable
{
    private FileStream? _lock;

    public InstanceRole Role { get; private set; } = InstanceRole.Standalone;

    public InstanceRole Claim()
    {
        if (Role != InstanceRole.Standalone || options.IsStandalone)
        {
            return Role;
        }

        try
        {
            CreatePrivateDirectory(paths.InstanceDirectory);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LogNoAccess(logger, e, paths.InstanceDirectory);
            return Role;
        }

        try
        {
            _lock = new FileStream(paths.InstanceLockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            Role = InstanceRole.Primary;
        }
        catch (IOException)
        {
            Role = InstanceRole.Secondary;
        }
        catch (UnauthorizedAccessException e)
        {
            LogNoAccess(logger, e, paths.InstanceLockFile);
        }

        return Role;
    }

    /// <summary>Lets another process become the running instance, once this one no longer listens for launches.</summary>
    public void Release() => _lock?.Dispose();

    public void Dispose() => Release();

    /// <summary>On Unix only the user may enter the directory, so no one else can reach the socket.</summary>
    private static void CreatePrivateDirectory(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
            return;
        }

        const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        Directory.CreateDirectory(directory, OwnerOnly);
        File.SetUnixFileMode(directory, OwnerOnly);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "No access to {Path}; Burl starts on its own and later launches are not forwarded to it")]
    private static partial void LogNoAccess(ILogger logger, Exception exception, string path);
}
