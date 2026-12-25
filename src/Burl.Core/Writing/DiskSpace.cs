using System.Globalization;
using System.Text;
using Burl.Core.Repositories;
using Burl.Core.Storage;

namespace Burl.Core.Writing;

/// <summary>
/// Adds up what a write puts on the disk, and refuses it before it starts when that does not fit. git finds out in the
/// middle: some files are written then and others deleted, and changes that it put aside may be in no list of stashes.
/// The old contents of replaced files do not count as free space, because a snapshot of the file system may keep them.
/// </summary>
/// <param name="repository">The repository.</param>
/// <param name="freeSpace">Tells what is free; null to check nothing.</param>
internal sealed class DiskSpace(RepositoryContext repository, IFreeSpace? freeSpace)
{
    /// <summary>What refs, trees, commits, merged files and the file system itself may take, and other programs meanwhile.</summary>
    internal const long Reserve = 16L * 1024 * 1024;

    private const long BlockSize = 4096;
    private long _files;
    private long _objects;

    /// <summary>Adds the contents that changes write. A file that several commits change is there only once.</summary>
    /// <param name="session">The write.</param>
    /// <param name="changes">The changes.</param>
    /// <param name="filtered">The sizes of contents that a filter makes larger, by object id.</param>
    /// <param name="cancellationToken">Cancels the reading of the sizes.</param>
    public async Task AddAsync(WriteSession session, IReadOnlyList<TreeChanges> changes, IReadOnlyDictionary<string, long> filtered, CancellationToken cancellationToken)
    {
        if (freeSpace is null)
        {
            return;
        }

        var sizes = await SizesAsync(session, changes.SelectMany(change => change.Contents).Select(content => content.ObjectId), cancellationToken);
        var files = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var content in changes.SelectMany(change => change.Contents))
        {
            var size = filtered.TryGetValue(content.ObjectId, out var larger) ? larger : WithLineEndings(sizes.GetValueOrDefault(content.ObjectId));
            files[content.Path] = Math.Max(files.GetValueOrDefault(content.Path), InBlocks(size));
        }

        _files += files.Values.Sum();
    }

    /// <summary>Adds changed files of the user that git puts into a stash.</summary>
    /// <param name="paths">The files; those that do not exist take nothing.</param>
    /// <param name="andBack">git also brings them back in the same write.</param>
    public void AddStashed(IEnumerable<string> paths, bool andBack)
    {
        var size = SizeOf(paths.Select(path => Path.Combine(repository.WorkingTree!, path)));
        _objects += size;
        _files += andBack ? size : 0;
    }

    /// <summary>Adds copies of files that the write puts into the working tree.</summary>
    /// <param name="files">The locations of the copies.</param>
    public void AddCopies(IEnumerable<string> files) => _files += SizeOf(files);

    /// <summary>Call it as the last check before anything is changed.</summary>
    /// <param name="downloads">What is stored in the repository before the write.</param>
    /// <exception cref="DiskFullException">The disk has too little space.</exception>
    public void EnsureEnough(long downloads = 0)
    {
        // git writes the new index beside the old one, and a rebase or stash another one.
        var index = new FileInfo(Path.Combine(repository.GitDirectory, "index"));
        var objects = _objects + downloads + Reserve + (index.Exists ? 2 * index.Length : 0);
        EnsureEnough(repository.CommonDirectory, objects);
        if (repository.WorkingTree is { } workingTree)
        {
            EnsureEnough(workingTree, objects + _files);
        }
    }

    private void EnsureEnough(string directory, long needed)
    {
        if (freeSpace?.Below(directory) is { } free && free < needed)
        {
            throw new DiskFullException(needed, free);
        }
    }

    private static long SizeOf(IEnumerable<string> files) =>
        files.Select(file => new FileInfo(file)).Where(file => file.Exists).Sum(file => InBlocks(file.Length));

    private static long InBlocks(long size) => (size + BlockSize - 1) / BlockSize * BlockSize;

    /// <summary>Every line gets one more byte with <c>core.autocrlf</c> or <c>eol=crlf</c>.</summary>
    private static long WithLineEndings(long size) => size + (size / 16);

    private static async Task<Dictionary<string, long>> SizesAsync(WriteSession session, IEnumerable<string> objectIds, CancellationToken cancellationToken)
    {
        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        var distinct = objectIds.Distinct(StringComparer.Ordinal).ToList();
        if (distinct.Count == 0)
        {
            return sizes;
        }

        using var input = new MemoryStream(Encoding.ASCII.GetBytes(string.Concat(distinct.Select(id => id + '\n'))));
        var result = await session.ReadAsync(["cat-file", "--batch-check"], input, cancellationToken);

        // <id> SP <type> SP <size>, or <id> SP missing.
        foreach (var line in Encoding.ASCII.GetString(result.StandardOutput.Span).Split('\n'))
        {
            if (line.Split(' ') is [var id, _, var size])
            {
                sizes[id] = long.Parse(size, NumberStyles.None, CultureInfo.InvariantCulture);
            }
        }

        return sizes;
    }
}

/// <summary>A write needs more space than the disk has; nothing was done.</summary>
public sealed class DiskFullException(long neededBytes, long freeBytes)
    : Exception($"Nothing was done: git may need {InMegabytes(neededBytes, up: true)} on the disk for this, and only {InMegabytes(freeBytes, up: false)} are free. Make some space, then try again.")
{
    public long NeededBytes => neededBytes;

    public long FreeBytes => freeBytes;

    /// <summary>Rounds so that the two numbers never look the same.</summary>
    private static string InMegabytes(long bytes, bool up)
    {
        const long Megabyte = 1024 * 1024;
        return ((bytes + (up ? Megabyte - 1 : 0)) / Megabyte).ToString("N0", CultureInfo.InvariantCulture) + " MB";
    }
}
