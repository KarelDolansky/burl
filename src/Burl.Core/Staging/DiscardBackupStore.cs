using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Burl.Core.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Burl.Core.Staging;

public sealed class DiscardBackupOptions
{
    /// <summary>Directory that holds one subdirectory per discard.</summary>
    [Required]
    public string Directory { get; set; } = string.Empty;

    /// <summary>How long a backup is kept for undo.</summary>
    [Range(typeof(TimeSpan), "00:01:00", "365.00:00:00")]
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(7);

    /// <summary>Largest total size of the files of one discard that is copied; a larger discard needs consent to skip the copy.</summary>
    [Range(1L, long.MaxValue)]
    public long MaxBytes { get; set; } = 512L * 1024 * 1024;

    /// <summary>Largest total size of the copies of all discards; the oldest are removed before their retention ends.</summary>
    [Range(1L, long.MaxValue)]
    public long MaxTotalBytes { get; set; } = 2L * 1024 * 1024 * 1024;
}

[OptionsValidator]
public sealed partial class DiscardBackupOptionsValidator : IValidateOptions<DiscardBackupOptions>;

/// <summary>What took the files away.</summary>
public enum DiscardCause
{
    /// <summary>The user discarded them.</summary>
    Discard,

    /// <summary>Conflicted files were replaced with the version of one side.</summary>
    TakeSide,

    /// <summary>A rebase, cherry-pick or revert left out the commit it stopped at.</summary>
    SkipCommit,

    /// <summary>A merge, rebase, cherry-pick or revert was aborted.</summary>
    Abort,
}

/// <summary>What a discard does to one path.</summary>
public enum DiscardKind
{
    /// <summary>A tracked file is set back to its index version (or recreated, when it was deleted).</summary>
    Restored,

    /// <summary>An untracked file, or one only marked for adding, is deleted.</summary>
    Deleted,
}

/// <summary>One file of a discard, as it was before and after.</summary>
/// <param name="Path">Repository-relative path.</param>
/// <param name="Kind">What the discard did.</param>
/// <param name="Backup">File name of the copy in the backup directory; <see langword="null"/> when the file did not exist.</param>
/// <param name="UnixMode">Permission bits of the original file (Linux and macOS).</param>
/// <param name="LinkTarget">The original was a symbolic link to this target.</param>
/// <param name="After">The state the discard left: <see cref="DiscardBackupStore.StateOf"/>; <see langword="null"/> while the discard runs.</param>
public sealed record DiscardedFile(string Path, DiscardKind Kind, string? Backup, int? UnixMode, string? LinkTarget, string? After);

/// <summary>The record of one discard.</summary>
/// <param name="Id">Names the backup in the undo request.</param>
/// <param name="Repository">Working tree the discard happened in.</param>
/// <param name="Created">When the discard happened.</param>
/// <param name="Complete">
/// The discard finished and <see cref="DiscardedFile.After"/> is recorded. Without it the discard still runs, or it was
/// interrupted: Burl or the computer stopped, or the record could not be written.
/// </param>
/// <param name="Files">The files.</param>
/// <param name="Cause">What took the files away; copies that do not say so are of a discard.</param>
public sealed record DiscardBackup(string Id, string Repository, DateTimeOffset Created, bool Complete, IReadOnlyList<DiscardedFile> Files, DiscardCause Cause = DiscardCause.Discard);

/// <summary>
/// Copies of discarded files in Burl's state directory, kept for <see cref="DiscardBackupOptions.Retention"/> and
/// within <see cref="DiscardBackupOptions.MaxTotalBytes"/>, so a discard can be undone. The copies never live in the
/// repository.
/// </summary>
public sealed partial class DiscardBackupStore(IOptions<DiscardBackupOptions> options, TimeProvider time, ILogger<DiscardBackupStore> logger)
{
    /// <summary>The state of a file that does not exist.</summary>
    public const string Missing = "missing";

    private const string ManifestName = "manifest.json";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>The time now, in UTC.</summary>
    internal DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <summary>The state a file is in: <c>missing</c>, <c>link:&lt;target&gt;</c> or the hash of its content.</summary>
    public static string StateOf(string location)
    {
        var info = new FileInfo(location);
        if (info.LinkTarget is { } target)
        {
            return "link:" + target;
        }

        return info.Exists ? Content.ContentHash.Of(File.ReadAllBytes(location)) : Missing;
    }

    /// <summary>Copies the files as they are now. Backups that are too old or do not fit are removed first.</summary>
    /// <param name="repository">Working tree the files belong to.</param>
    /// <param name="cause">What takes the files away.</param>
    /// <param name="files">Repository-relative path, absolute location and what the discard will do.</param>
    /// <param name="cancellationToken">Cancels the copy.</param>
    /// <exception cref="DiscardBackupTooLargeException">The files are larger than <see cref="DiscardBackupOptions.MaxBytes"/>.</exception>
    public async Task<DiscardBackup> CreateAsync(
        string repository,
        DiscardCause cause,
        IReadOnlyList<(string Path, string Location, DiscardKind Kind)> files,
        CancellationToken cancellationToken)
    {
        var total = files.Sum(file => File.Exists(file.Location) && new FileInfo(file.Location).LinkTarget is null ? new FileInfo(file.Location).Length : 0);
        if (total > options.Value.MaxBytes)
        {
            throw new DiscardBackupTooLargeException(total, options.Value.MaxBytes);
        }

        Prune(total);
        var now = time.GetUtcNow();
        var id = $"{now.ToString("yyyyMMdd'T'HHmmssfff", CultureInfo.InvariantCulture)}-{Guid.NewGuid():N}"[..27];
        var directory = Directory.CreateDirectory(Path.Combine(options.Value.Directory, id));
        try
        {
            var backup = new DiscardBackup(id, repository, now, Complete: false, Copy(files, directory.FullName, cancellationToken), cause);
            await DiskFlush.FilesAsync([.. backup.Files.Where(file => file.Backup is not null).Select(file => CopyOf(backup, file))], cancellationToken);
            await WriteManifestAsync(backup, cancellationToken);
            return backup;
        }
        catch
        {
            Remove(directory);
            throw;
        }
    }

    private static List<DiscardedFile> Copy(
        IReadOnlyList<(string Path, string Location, DiscardKind Kind)> files,
        string directory,
        CancellationToken cancellationToken)
    {
        var copied = new List<DiscardedFile>(files.Count);
        for (var i = 0; i < files.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (path, location, kind) = files[i];
            var info = new FileInfo(location);
            if (info.LinkTarget is { } target)
            {
                copied.Add(new DiscardedFile(path, kind, Backup: null, UnixMode: null, target, After: null));
            }
            else if (info.Exists)
            {
                var copy = i.ToString(CultureInfo.InvariantCulture);
                File.Copy(location, Path.Combine(directory, copy));
                int? mode = OperatingSystem.IsWindows() ? null : (int)File.GetUnixFileMode(location);
                copied.Add(new DiscardedFile(path, kind, copy, mode, LinkTarget: null, After: null));
            }
            else
            {
                copied.Add(new DiscardedFile(path, kind, Backup: null, UnixMode: null, LinkTarget: null, After: null));
            }
        }

        return copied;
    }

    /// <summary>Records the state the discard left each file in.</summary>
    public async Task<DiscardBackup> CompleteAsync(DiscardBackup backup, IReadOnlyDictionary<string, string> after, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(backup);
        ArgumentNullException.ThrowIfNull(after);
        var complete = backup with
        {
            Complete = true,
            Files = [.. backup.Files.Select(file => file with { After = after[file.Path] })],
        };
        await WriteManifestAsync(complete, cancellationToken);
        return complete;
    }

    /// <summary>Completes the backup of a discard that failed: it keeps the files that were discarded until then, and goes away without any.</summary>
    /// <param name="backup">The backup.</param>
    /// <param name="after">The state of each discarded file.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    public async Task CompletePartlyAsync(DiscardBackup backup, IReadOnlyDictionary<string, string> after, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(backup);
        ArgumentNullException.ThrowIfNull(after);
        if (after.Count == 0)
        {
            Delete(backup);
            return;
        }

        await CompleteAsync(backup with { Files = [.. backup.Files.Where(file => after.ContainsKey(file.Path))] }, after, cancellationToken);
    }

    /// <exception cref="DiscardBackupNotFoundException">No backup has this id (unknown, expired or undone).</exception>
    public async Task<DiscardBackup> ReadAsync(string id, CancellationToken cancellationToken)
    {
        return (IdPattern().IsMatch(id) ? await ReadManifestAsync(id, cancellationToken) : null) ?? throw new DiscardBackupNotFoundException(id);
    }

    /// <summary>The backups of a working tree that are not older than the retention, newest first; also those that are not complete.</summary>
    /// <param name="repository">The working tree.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public async Task<IReadOnlyList<DiscardBackup>> ListAsync(string repository, CancellationToken cancellationToken)
    {
        var backups = new List<DiscardBackup>();
        foreach (var directory in NewestFirst().Where(directory => !IsExpired(directory)))
        {
            if (await ReadManifestAsync(directory.Name, cancellationToken) is { } backup && BelongsTo(backup, repository))
            {
                backups.Add(backup);
            }
        }

        return backups;
    }

    /// <summary>Whether the discard happened in this working tree.</summary>
    public static bool BelongsTo(DiscardBackup backup, string workingTree)
    {
        ArgumentNullException.ThrowIfNull(backup);
        return string.Equals(backup.Repository, workingTree, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    /// <summary>The state of a file before the discard: <see cref="StateOf"/>.</summary>
    public string OriginalStateOf(DiscardBackup backup, DiscardedFile file)
    {
        ArgumentNullException.ThrowIfNull(backup);
        ArgumentNullException.ThrowIfNull(file);
        return file.LinkTarget is { } target ? "link:" + target
            : file.Backup is null ? Missing
            : StateOf(CopyOf(backup, file));
    }

    /// <summary>Whether a file is as it was before the discard. Reads its content only when the sizes are the same.</summary>
    public bool IsAsBefore(DiscardBackup backup, DiscardedFile file, string location)
    {
        ArgumentNullException.ThrowIfNull(backup);
        ArgumentNullException.ThrowIfNull(file);
        var info = new FileInfo(location);
        var hasOtherSize = file.Backup is not null && info.LinkTarget is null && info.Exists && info.Length != new FileInfo(CopyOf(backup, file)).Length;
        return !hasOtherSize && StateOf(location) == OriginalStateOf(backup, file);
    }

    /// <summary>The location of a file's copy.</summary>
    public string CopyOf(DiscardBackup backup, DiscardedFile file)
    {
        ArgumentNullException.ThrowIfNull(backup);
        ArgumentNullException.ThrowIfNull(file);
        return Path.Combine(options.Value.Directory, backup.Id, file.Backup ?? throw new ArgumentException("The file has no copy.", nameof(file)));
    }

    public void Delete(DiscardBackup backup)
    {
        ArgumentNullException.ThrowIfNull(backup);
        Remove(new DirectoryInfo(Path.Combine(options.Value.Directory, backup.Id)));
    }

    /// <summary>
    /// Removes a backup, its manifest first: without one, a copy that another program holds open belongs to no discard.
    /// It is removed after the retention, and must not stop the discard or undo that is going on.
    /// </summary>
    private void Remove(DirectoryInfo directory)
    {
        try
        {
            File.Delete(Path.Combine(directory.FullName, ManifestName));
            if (OperatingSystem.IsWindows())
            {
                foreach (var copy in directory.EnumerateFiles().Where(file => file.IsReadOnly))
                {
                    copy.IsReadOnly = false;
                }
            }

            directory.Delete(recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogRemoveFailed(logger, directory.Name, ex);
        }
    }

    /// <summary>Removes the backups older than the retention, and the oldest ones while all take more than the total limit.</summary>
    public void Prune() => Prune(neededBytes: 0);

    private void Prune(long neededBytes)
    {
        var total = neededBytes;
        foreach (var directory in NewestFirst())
        {
            total += directory.EnumerateFiles().Sum(file => file.Length);
            if (total > options.Value.MaxTotalBytes || IsExpired(directory))
            {
                Remove(directory);
            }
        }
    }

    /// <summary>The directories of the backups; their names start with the time of the discard.</summary>
    private List<DirectoryInfo> NewestFirst()
    {
        var root = new DirectoryInfo(options.Value.Directory);
        return root.Exists
            ? [.. root.EnumerateDirectories().Where(directory => IdPattern().IsMatch(directory.Name)).OrderByDescending(directory => directory.Name, StringComparer.Ordinal)]
            : [];
    }

    private bool IsExpired(DirectoryInfo directory) => directory.CreationTimeUtc < (time.GetUtcNow() - options.Value.Retention).UtcDateTime;

    /// <returns><see langword="null"/> when the backup is damaged or gone, or was not finished: the discard did not start then.</returns>
    private async Task<DiscardBackup?> ReadManifestAsync(string id, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = File.OpenRead(Path.Combine(options.Value.Directory, id, ManifestName));
            return await JsonSerializer.DeserializeAsync<DiscardBackup>(stream, Json, cancellationToken);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            return null;
        }
    }

    private async Task WriteManifestAsync(DiscardBackup backup, CancellationToken cancellationToken)
    {
        var directory = Path.Combine(options.Value.Directory, backup.Id);
        var temporary = Path.Combine(directory, ManifestName + ".tmp");
        await using (var stream = File.Create(temporary))
        {
            await JsonSerializer.SerializeAsync(stream, backup, Json, cancellationToken);
            stream.Flush(flushToDisk: true);
        }

        var manifest = Path.Combine(directory, ManifestName);
        File.Move(temporary, manifest, overwrite: true);
        await DiskFlush.FilesAsync([manifest], cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Removing the discard backup {Id} failed")]
    private static partial void LogRemoveFailed(ILogger logger, string id, Exception exception);

    [GeneratedRegex("^[0-9]{8}T[0-9]{9}-[0-9a-f]{8}$")]
    private static partial Regex IdPattern();
}

/// <summary>No backup has the id: it is unknown, expired or already undone.</summary>
public sealed class DiscardBackupNotFoundException(string id) : Exception($"There is no discard '{id}' to undo; it may have expired or been undone already.");

/// <summary>The files are too large to copy before they are discarded or replaced.</summary>
public sealed class DiscardBackupTooLargeException(long totalBytes, long maxBytes)
    : Exception($"The files that would be lost take {totalBytes} bytes, more than the {maxBytes} bytes Burl copies for undo.")
{
    public long TotalBytes => totalBytes;

    public long MaxBytes => maxBytes;
}
