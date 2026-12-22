using Burl.Core.Storage;

namespace Burl.Host.Features.App;

/// <summary>The damaged files found in this session, shown to the user until they dismiss the notice.</summary>
internal sealed partial class DamagedFiles(AppNotifications notifications, ILogger<DamagedFiles> logger) : IDamagedFiles
{
    private readonly Lock _lock = new();
    private readonly List<DamagedFile> _files = [];

    public void Report(DamagedFile file)
    {
        LogDamagedFile(logger, file.Path, file.KeptAs, file.Reason);
        lock (_lock)
        {
            _files.Add(file);
        }

        notifications.Publish(AppNotifications.DamagedFilesChanged);
    }

    public IReadOnlyList<DamagedFile> List()
    {
        lock (_lock)
        {
            return [.. _files];
        }
    }

    public void Dismiss()
    {
        lock (_lock)
        {
            _files.Clear();
        }

        notifications.Publish(AppNotifications.DamagedFilesChanged);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The file {Path} is damaged; going on with the defaults. It was kept as {KeptAs}. {Reason}")]
    private static partial void LogDamagedFile(ILogger logger, string path, string? keptAs, string reason);
}
