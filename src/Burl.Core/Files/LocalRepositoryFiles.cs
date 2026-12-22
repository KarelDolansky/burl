using System.Text;
using Burl.Core.Content;
using Burl.Core.Repositories;

namespace Burl.Core.Files;

/// <summary>The files of a repository on this machine.</summary>
public sealed class LocalRepositoryFiles : IRepositoryFiles
{
    public static LocalRepositoryFiles Instance { get; } = new();

    private LocalRepositoryFiles()
    {
    }

    public string Combine(string directory, params string[] relativePaths) => Path.Combine([directory, .. relativePaths]);

    public Task<IReadOnlySet<string>> ExistingAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(paths);
        IReadOnlySet<string> existing = paths.Where(path => File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget is not null).ToHashSet(StringComparer.Ordinal);
        return Task.FromResult(existing);
    }

    public async Task<StoredFile> ReadAsync(string path, long limit, CancellationToken cancellationToken)
    {
        var file = new FileInfo(path);
        if (!file.Exists)
        {
            return StoredFile.Missing;
        }

        return file.Length > limit
            ? new StoredFile(true, file.Length, null)
            : new StoredFile(true, file.Length, await File.ReadAllBytesAsync(path, cancellationToken));
    }

    public async Task<WorkingTreeEntry> ReadWorkingTreeAsync(string workingTree, string path, long limit, CancellationToken cancellationToken)
    {
        var location = RepositoryPath.ResolveInWorkingTree(workingTree, path);
        var file = new FileInfo(location);
        if (file.LinkTarget is { } target)
        {
            return new WorkingTreeEntry(WorkingTreeEntryKind.SymbolicLink, 0, Encoding.UTF8.GetBytes(target.Replace('\\', '/')));
        }

        if (!file.Exists)
        {
            return new WorkingTreeEntry(WorkingTreeEntryKind.Missing, 0, null);
        }

        if (FileType.Of(location) == FileKind.Other)
        {
            // Opening a FIFO would block; git does not track such files either.
            return new WorkingTreeEntry(WorkingTreeEntryKind.Other, 0, null);
        }

        return file.Length > limit
            ? new WorkingTreeEntry(WorkingTreeEntryKind.TooLarge, file.Length, null)
            : new WorkingTreeEntry(WorkingTreeEntryKind.File, file.Length, await File.ReadAllBytesAsync(location, cancellationToken));
    }
}
