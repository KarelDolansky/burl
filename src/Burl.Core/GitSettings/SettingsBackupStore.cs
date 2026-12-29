using System.ComponentModel.DataAnnotations;
using Burl.Core.Content;
using Burl.Core.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Burl.Core.GitSettings;

public sealed class SettingsBackupOptions
{
    /// <summary>Directory that holds one subdirectory per change.</summary>
    [Required]
    public string Directory { get; set; } = string.Empty;

    /// <summary>How long the earlier files are kept.</summary>
    [Range(typeof(TimeSpan), "00:01:00", "3650.00:00:00")]
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(30);
}

[OptionsValidator]
public sealed partial class SettingsBackupOptionsValidator : IValidateOptions<SettingsBackupOptions>;

/// <summary>A config file as it was before a change.</summary>
/// <param name="Id">Names the change in the undo request.</param>
/// <param name="File">The config file.</param>
/// <param name="Created">When it was changed.</param>
/// <param name="HadFile">There was a file.</param>
/// <param name="After">The hash of what Burl has written.</param>
internal sealed record SettingsBackup(string Id, string File, DateTimeOffset Created, bool HadFile, string After);

/// <summary>Keeps the config files that Burl replaces, in its state directory. They can contain secrets, so only the user reads them.</summary>
public sealed partial class SettingsBackupStore(IOptions<SettingsBackupOptions> options, TimeProvider time, ILogger<SettingsBackupStore> logger)
{
    private const string CopyName = "config";

    private readonly CopyDirectories _directories = new(options.Value.Directory, options.Value.Retention, time, (name, exception) => LogRemoveFailed(logger, name, exception));

    /// <summary>A directory of Burl's own, once <see cref="EnsureRoot"/> has made it.</summary>
    internal string Root => options.Value.Directory;

    internal void EnsureRoot() => CreatePrivate(Root);

    /// <summary>Makes the directory of one change.</summary>
    internal (DirectoryInfo Directory, DateTimeOffset Created) Create()
    {
        EnsureRoot();
        var created = _directories.Create();
        CreatePrivate(created.Directory.FullName);
        return created;
    }

    /// <summary>Writes a file that only the user can read.</summary>
    internal static async Task WritePrivateAsync(string file, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        await using var stream = new FileStream(file, options);
        await stream.WriteAsync(content, cancellationToken);
        stream.Flush(flushToDisk: true);
    }

    /// <summary>Keeps the file as it is now, before Burl replaces it. Afterwards the copy is on the disk.</summary>
    internal async Task<SettingsBackup> KeepAsync(DirectoryInfo directory, DateTimeOffset created, string file, byte[]? before, byte[] after, CancellationToken cancellationToken)
    {
        if (before is not null)
        {
            var copy = Path.Combine(directory.FullName, CopyName);
            await WritePrivateAsync(copy, before, cancellationToken);
            await DiskFlush.FilesAsync([copy], cancellationToken);
        }

        var backup = new SettingsBackup(directory.Name, file, created, before is not null, ContentHash.Of(after));
        await _directories.WriteManifestAsync(backup.Id, backup, cancellationToken);
        return backup;
    }

    /// <summary>Removes the directory of a change that was not made.</summary>
    internal void Remove(DirectoryInfo directory) => _directories.Remove(directory);

    /// <returns><see langword="null"/> when there is none.</returns>
    internal Task<SettingsBackup?> FindAsync(string id, CancellationToken cancellationToken) =>
        _directories.ReadManifestAsync<SettingsBackup>(id, cancellationToken);

    internal Task<byte[]> ReadAsync(SettingsBackup backup, CancellationToken cancellationToken) =>
        File.ReadAllBytesAsync(CopyOf(backup), cancellationToken);

    /// <summary>The file as it was before the change, when there was one.</summary>
    internal string CopyOf(SettingsBackup backup) => Path.Combine(Root, backup.Id, CopyName);

    /// <summary>Removes the files older than the retention.</summary>
    public void Prune()
    {
        foreach (var directory in _directories.NewestFirst().Where(_directories.IsExpired))
        {
            _directories.Remove(directory);
        }
    }

    private static void CreatePrivate(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
            return;
        }

        const UnixFileMode OnlyUser = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        Directory.CreateDirectory(directory, OnlyUser);
        File.SetUnixFileMode(directory, OnlyUser);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Removing the earlier config file {Id} failed")]
    private static partial void LogRemoveFailed(ILogger logger, string id, Exception exception);
}
