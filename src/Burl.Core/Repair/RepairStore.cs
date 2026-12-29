using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Burl.Core.Content;
using Burl.Core.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Burl.Core.Repair;

public sealed class RepairOptions
{
    /// <summary>Directory that holds one subdirectory per repair.</summary>
    [Required]
    public string Directory { get; set; } = string.Empty;

    /// <summary>How long the damaged files are kept.</summary>
    [Range(typeof(TimeSpan), "00:01:00", "3650.00:00:00")]
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(30);

    /// <summary>How long <c>git fsck</c> may read all commits and directories.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "1.00:00:00")]
    public TimeSpan CheckTimeout { get; set; } = TimeSpan.FromHours(1);
}

[OptionsValidator]
public sealed partial class RepairOptionsValidator : IValidateOptions<RepairOptions>;

/// <summary>What a damaged file was for.</summary>
public enum DamagedFileKind
{
    Head,
    Index,
    StoredObject,
}

/// <param name="Kind">What it was for.</param>
/// <param name="Location">Where it was.</param>
/// <param name="Copy">The name of its copy; <see langword="null"/> when there was no file.</param>
/// <param name="After">The hash of what the repair has put in its place, for HEAD and the index.</param>
public sealed record RepairedFile(DamagedFileKind Kind, string Location, string? Copy, string? After);

/// <summary>The damaged files of one repair.</summary>
/// <param name="Id">Names the repair in the undo request.</param>
/// <param name="GitDirectory">The git directory of the working tree.</param>
/// <param name="Created">When it was.</param>
/// <param name="Files">The files.</param>
public sealed record RepairCopies(string Id, string GitDirectory, DateTimeOffset Created, IReadOnlyList<RepairedFile> Files);

/// <summary>Keeps the damaged files that a repair replaces, in Burl's state directory.</summary>
public sealed partial class RepairStore(IOptions<RepairOptions> options, TimeProvider time, ILogger<RepairStore> logger)
{
    private readonly CopyDirectories _directories = new(options.Value.Directory, options.Value.Retention, time, (name, exception) => LogRemoveFailed(logger, name, exception));

    /// <summary>Copies the files and waits until the copies are on the disk.</summary>
    /// <exception cref="DamagedFilesNotCopiedException">The disk is full, or one of the files cannot be read.</exception>
    public async Task<RepairCopies> CreateAsync(string gitDirectory, IReadOnlyList<(DamagedFileKind Kind, string Location)> files, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);
        try
        {
            return await CopyAsync(gitDirectory, files, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new DamagedFilesNotCopiedException(options.Value.Directory, exception);
        }
    }

    private async Task<RepairCopies> CopyAsync(string gitDirectory, IReadOnlyList<(DamagedFileKind Kind, string Location)> files, CancellationToken cancellationToken)
    {
        var (directory, now) = _directories.Create();
        try
        {
            var copied = new List<RepairedFile>(files.Count);
            foreach (var (kind, location) in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = File.Exists(location) && FileType.Of(location) != FileKind.Other ? copied.Count.ToString(CultureInfo.InvariantCulture) : null;
                if (name is not null)
                {
                    File.Copy(location, Path.Combine(directory.FullName, name));
                }

                copied.Add(new RepairedFile(kind, location, name, After: null));
            }

            var copies = new RepairCopies(directory.Name, gitDirectory, now, copied);
            await DiskFlush.FilesAsync([.. copied.Where(file => file.Copy is not null).Select(file => Path.Combine(directory.FullName, file.Copy!))], cancellationToken);
            await _directories.WriteManifestAsync(copies.Id, copies, cancellationToken);
            return copies;
        }
        catch
        {
            _directories.Remove(directory);
            throw;
        }
    }

    /// <summary>Notes what the repair has written to HEAD or to the index, so that an undo takes back nothing else.</summary>
    public async Task CompleteAsync(RepairCopies copies, DamagedFileKind kind, ReadOnlyMemory<byte> written, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(copies);
        var complete = copies with { Files = [.. copies.Files.Select(file => file.Kind == kind ? file with { After = ContentHash.Of(written.Span) } : file)] };
        await _directories.WriteManifestAsync(copies.Id, complete, cancellationToken);
    }

    /// <exception cref="RepairNotFoundException">No repair of this working tree has the id.</exception>
    public async Task<RepairCopies> ReadAsync(string id, string gitDirectory, CancellationToken cancellationToken) =>
        await _directories.ReadManifestAsync<RepairCopies>(id, cancellationToken) is { } copies && string.Equals(copies.GitDirectory, gitDirectory, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            ? copies
            : throw new RepairNotFoundException(id);

    /// <summary>The damaged file; empty when there was none.</summary>
    public async Task<byte[]> ReadCopyAsync(RepairCopies copies, RepairedFile file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        return file.Copy is null ? [] : await File.ReadAllBytesAsync(Path.Combine(DirectoryOf(copies), file.Copy), cancellationToken);
    }

    /// <summary>Where the copies are.</summary>
    public string DirectoryOf(RepairCopies copies)
    {
        ArgumentNullException.ThrowIfNull(copies);
        return Path.Combine(options.Value.Directory, copies.Id);
    }

    /// <summary>When the copies are removed.</summary>
    public DateTimeOffset KeptUntil(RepairCopies copies)
    {
        ArgumentNullException.ThrowIfNull(copies);
        return copies.Created + options.Value.Retention;
    }

    /// <summary>Removes the copies older than the retention.</summary>
    public void Prune()
    {
        foreach (var directory in _directories.NewestFirst().Where(_directories.IsExpired))
        {
            _directories.Remove(directory);
        }
    }

    /// <summary>The hash of a file; that of no content when there is none.</summary>
    internal static string HashOf(string location) => ContentHash.Of(File.Exists(location) ? File.ReadAllBytes(location) : []);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Removing the copies of the repair {Id} failed")]
    private static partial void LogRemoveFailed(ILogger logger, string id, Exception exception);
}
