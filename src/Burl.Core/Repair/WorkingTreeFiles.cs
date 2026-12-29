using System.Text;
using Burl.Core.Content;
using Burl.Core.Files;
using Burl.Core.Git;
using Burl.Core.Repositories;
using Burl.Core.Writing;

namespace Burl.Core.Repair;

/// <summary>Reads what git would store of the working tree. It needs no index, and changes nothing.</summary>
/// <param name="repository">The repository.</param>
/// <param name="workingTree">Its working tree.</param>
/// <param name="idLength">The number of characters of an id.</param>
/// <param name="cancellationToken">Cancels the reading.</param>
internal sealed class WorkingTreeFiles(RepositoryContext repository, string workingTree, int idLength, CancellationToken cancellationToken)
{
    private const string BlobType = "blob";
    private const string GitName = ".git";

    /// <summary>How many files are looked at. The commit that got lost has the last written ones.</summary>
    private const int MaxFiles = 100_000;

    private const long MaxBytes = 4L << 30;

    private readonly Dictionary<string, string> _ids = new(StringComparer.Ordinal);
    private readonly HashSet<string> _skipped = new(StringComparer.Ordinal);
    private readonly List<TreeItem> _repositories = [];
    private Dictionary<string, FileInfo>? _files;
    private bool _hasModes;

    private static readonly EnumerationOptions All = new() { AttributesToSkip = 0, IgnoreInaccessible = true };
    private static readonly IReadOnlySet<int> AnyExitCode = new HashSet<int> { 0, 1, 2, 128 };

    /// <summary>How many files were not looked at, because there are too many or they are too large.</summary>
    public int Skipped => _skipped.Count;

    /// <summary>All files that git does not ignore, and the ignored ones of a commit, as git would store them.</summary>
    /// <param name="before">The files of the commit. One that was not looked at counts as not changed.</param>
    public async Task<IReadOnlyList<TreeItem>> ReadAsync(IReadOnlyList<TreeItem> before)
    {
        var known = before.DistinctBy(item => item.Path).ToDictionary(item => item.Path, StringComparer.Ordinal);
        if (_files is null)
        {
            _files = (await ListAsync()).ToDictionary(file => file.Path, file => file.Info, StringComparer.Ordinal);
            _hasModes = !OperatingSystem.IsWindows() && await HasModesAsync();
        }

        var files = new Dictionary<string, FileInfo>(_files, StringComparer.Ordinal);
        foreach (var path in known.Keys.Where(path => !files.ContainsKey(path)))
        {
            if (LocationOf(path) is { } location && new FileInfo(location) is { Exists: true } ignored)
            {
                files.Add(path, ignored);
            }
        }

        await HashLastAsync(files);
        var items = new List<TreeItem>();
        foreach (var (path, info) in files)
        {
            var item = known.GetValueOrDefault(path);
            if (info.LinkTarget is not null)
            {
                items.Add(TreeItem.At(TreeItem.LinkMode, LinkAt(info.FullName)!.Id, path));
            }
            else if (!_ids.TryGetValue(path, out var id))
            {
                items.AddRange(item is null ? [] : [item]);
            }
            else
            {
                var isStoredAsItIs = item is not null && item.ObjectId != id && await IdOfAsync(info.FullName) == item.ObjectId;
                items.Add(TreeItem.At(ModeOf(info, item, _hasModes), isStoredAsItIs ? item!.ObjectId : id, path));
            }
        }

        var repositories = _repositories.Select(repository => repository.Name).ToHashSet(StringComparer.Ordinal);
        items.AddRange(_repositories);
        items.AddRange(before.Where(item => item.IsSubmodule && !repositories.Contains(item.Name)));
        return items;
    }

    /// <summary>Hashes the files that were written last. One that is too large does not stop the older ones.</summary>
    private async Task HashLastAsync(Dictionary<string, FileInfo> files)
    {
        var last = new List<string>();
        var (count, bytes) = (0, 0L);
        foreach (var (path, info) in files.Where(file => file.Value.LinkTarget is null).OrderByDescending(file => file.Value.LastWriteTimeUtc))
        {
            if (count == MaxFiles || info.Length > MaxBytes - bytes)
            {
                _skipped.Add(path);
                continue;
            }

            count++;
            bytes += info.Length;
            if (!_ids.ContainsKey(path))
            {
                last.Add(path);
            }
        }

        foreach (var (path, id) in await HashAsync(last))
        {
            _ids[path] = id;
        }

        _skipped.ExceptWith(_ids.Keys);
    }

    /// <summary>The ids that the files would get, by path. git stops at the first one that it cannot read, so it gets them one by one then.</summary>
    public async Task<Dictionary<string, string>> HashAsync(IReadOnlyList<string> files)
    {
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var batch in PathBatches.Split(files))
        {
            var hashed = await repository.Runner.RunAsync(repository.Request(["hash-object", "--", .. batch]) with { SuccessExitCodes = AnyExitCode }, cancellationToken);
            if (hashed.ExitCode == 0)
            {
                foreach (var (file, id) in batch.Zip(Encoding.UTF8.GetString(hashed.StandardOutput.Span).TrimEnd().Split('\n')))
                {
                    ids[file] = id;
                }
            }
            else if (batch.Count > 1)
            {
                foreach (var file in batch)
                {
                    foreach (var (path, id) in await HashAsync([file]))
                    {
                        ids[path] = id;
                    }
                }
            }
        }

        return ids;
    }

    /// <summary>The id of the bytes of a file as they are; <see langword="null"/> when it cannot be read.</summary>
    public async Task<string?> IdOfAsync(string location)
    {
        try
        {
            return await FileObjectId.OfAsync(location, idLength, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>What git stores of a symbolic link; <see langword="null"/> when it is none.</summary>
    public RebuiltObject? LinkAt(string location) =>
        new FileInfo(location).LinkTarget is { } target
            ? RebuiltObject.Of(BlobType, Encoding.UTF8.GetBytes(OperatingSystem.IsWindows() ? target.Replace('\\', '/') : target), idLength, ObjectSource.WorkingTree)
            : null;

    /// <summary>Where a path is; <see langword="null"/> when it leads out of the working tree.</summary>
    public string? LocationOf(string path)
    {
        try
        {
            return RepositoryPath.ResolveInWorkingTree(workingTree, path);
        }
        catch (InvalidRepositoryPathException)
        {
            return null;
        }
    }

    /// <summary>Goes through the directories level by level, and not into ignored ones and other repositories, of which git stores the commit.</summary>
    private async Task<List<(string Path, FileInfo Info)>> ListAsync()
    {
        var files = new List<(string Path, FileInfo Info)>();
        IReadOnlyList<string> level = [string.Empty];
        while (level.Count > 0)
        {
            var found = level
                .SelectMany(directory => EntriesOf(directory).Select(info => (Path: $"{directory}{info.Name}", Info: info)))
                .Where(entry => entry.Info.Name != GitName)
                .ToList();
            var ignored = await IgnoredAsync(found.Select(entry => entry.Path));
            found.RemoveAll(entry => ignored.Contains(entry.Path));
            files.AddRange(found
                .Where(entry => entry.Info.LinkTarget is not null || (entry.Info is FileInfo && FileType.Of(entry.Info.FullName) == FileKind.Regular))
                .Select(entry => (entry.Path, new FileInfo(entry.Info.FullName))));
            var directories = found.Where(entry => entry.Info is DirectoryInfo { LinkTarget: null }).ToLookup(entry => Path.Exists(Path.Combine(entry.Info.FullName, GitName)));
            _repositories.AddRange(directories[true]
                .Select(entry => (entry.Path, Commit: GitFolder.Find(entry.Info.FullName)?.ReadCommit(idLength)))
                .Where(entry => entry.Commit is not null)
                .Select(entry => TreeItem.At(TreeItem.SubmoduleMode, entry.Commit!, entry.Path)));
            level = [.. directories[false].Select(entry => entry.Path + '/')];
        }

        return files;
    }

    private FileSystemInfo[] EntriesOf(string directory)
    {
        try
        {
            return new DirectoryInfo(Path.Combine(workingTree, directory)).GetFileSystemInfos("*", All);
        }
        catch (IOException)
        {
            return [];
        }
    }

    private async Task<HashSet<string>> IgnoredAsync(IEnumerable<string> paths)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(string.Concat(paths.Select(path => path + '\0'))));
        var ignored = await repository.Runner.RunAsync(repository.Request("check-ignore", "--no-index", "--stdin", "-z") with { StandardInput = input, SuccessExitCodes = AnyExitCode }, cancellationToken);
        return Encoding.UTF8.GetString(ignored.StandardOutput.Span).Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Whether the disk tells which files are programs. git finds that out when it makes a repository.</summary>
    private async Task<bool> HasModesAsync()
    {
        var mode = await repository.Runner.RunAsync(repository.Request("config", "--get", "core.fileMode") with { SuccessExitCodes = AnyExitCode }, cancellationToken);
        var value = Encoding.UTF8.GetString(mode.StandardOutput.Span).Trim();
        return value.Length == 0 || RepositoryConfig.IsTrue(value);
    }

    private static string ModeOf(FileInfo info, TreeItem? before, bool hasModes) =>
        !hasModes || OperatingSystem.IsWindows() ? (before is { IsLink: false, IsSubmodule: false } ? before.Mode : TreeItem.FileMode)
        : info.UnixFileMode.HasFlag(UnixFileMode.UserExecute) ? TreeItem.ProgramMode
        : TreeItem.FileMode;
}
