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

        await using var stream = SharedFileReader.TryOpen(path);
        if (stream is null)
        {
            return StoredFile.Missing;
        }

        var content = stream.Length > limit ? null : await SharedFileReader.ReadToEndAsync(stream, limit, cancellationToken);
        return new StoredFile(true, content?.LongLength ?? stream.Length, content);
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

        await using var stream = SharedFileReader.TryOpen(location);
        if (stream is null)
        {
            return new WorkingTreeEntry(WorkingTreeEntryKind.Missing, 0, null);
        }

        var content = stream.Length > limit ? null : await SharedFileReader.ReadToEndAsync(stream, limit, cancellationToken);
        return content is null
            ? new WorkingTreeEntry(WorkingTreeEntryKind.TooLarge, stream.Length, null)
            : new WorkingTreeEntry(WorkingTreeEntryKind.File, content.LongLength, content);
    }
}
