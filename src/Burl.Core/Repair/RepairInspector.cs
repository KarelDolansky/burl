using System.Globalization;
using System.Text;
using Burl.Core.Content;
using Burl.Core.Files;
using Burl.Core.Git;
using Burl.Core.Operations;
using Burl.Core.Parsing;
using Burl.Core.Refs;
using Burl.Core.Repositories;
using Burl.Core.Writing;

namespace Burl.Core.Repair;

/// <summary>A broken object with what brings it back.</summary>
/// <param name="Object">The object.</param>
/// <param name="DamagedFile">Its file, if it has one.</param>
/// <param name="File">The file of the working tree with the content.</param>
/// <param name="IsConverted">git converts the file before it stores it.</param>
/// <param name="Rebuilt">The content, when it is not in a file.</param>
internal sealed record RepairStep(BrokenObject Object, DamagedObject? DamagedFile, string? File = null, bool IsConverted = false, RebuiltObject? Rebuilt = null);

/// <summary>What is damaged, with the steps of a repair.</summary>
/// <param name="Index">The index.</param>
/// <param name="Steps">The broken objects.</param>
/// <param name="HasCommit">False before the first commit.</param>
internal sealed record RepairFindings(IndexCondition Index, IReadOnlyList<RepairStep> Steps, bool HasCommit)
{
    public RepairPlan Plan => new(Index, [.. Steps.Select(step => step.Object)]);
}

/// <summary>
/// Looks for damaged files in a repository and for what has their contents. It only reads. All objects with files of
/// their own are read, because a power failure damages the last written files, and packs are on the disk before git
/// uses them. Missing ones are looked for in the last commit and in the index only: <c>git fsck</c> finds the others.
/// </summary>
internal sealed class RepairInspector
{
    private const string CommitType = "commit";

    /// <summary>The last commits of the reflogs that are looked at. A power failure takes only what was just written.</summary>
    private const int MaxRecordedCommits = 1000;

    private static readonly IReadOnlySet<int> AnyExitCode = new HashSet<int> { 0, 1, 2, 128 };

    private readonly RepositoryContext _repository;
    private readonly CancellationToken _cancellationToken;

    /// <summary>What was made again, by id.</summary>
    private readonly Dictionary<string, RebuiltObject> _rebuilt = new(StringComparer.Ordinal);

    /// <summary>The directories and files of the last commit and of the index, by id.</summary>
    private readonly Dictionary<string, (BrokenObjectKind Kind, List<TreeItem> Items)> _named = new(StringComparer.Ordinal);

    private RepairInspector(RepositoryContext repository, CancellationToken cancellationToken)
    {
        _repository = repository;
        _cancellationToken = cancellationToken;
    }

    /// <exception cref="RemoteRepositoryReadOnlyException">The repository was opened over SSH.</exception>
    /// <exception cref="ConfigDamagedException">The config is damaged.</exception>
    /// <exception cref="RefsDamagedException">Branches got lost with a damaged file.</exception>
    public static Task<RepairFindings> InspectAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        RemoteRepositoryReadOnlyException.ThrowIfRemote(repository);
        DamagedConfigFile.EnsureNone(repository);
        DamagedRefFiles.EnsureNone(repository);
        return new RepairInspector(repository, cancellationToken).InspectAsync();
    }

    private async Task<RepairFindings> InspectAsync()
    {
        var isIndexDamaged = !_repository.IsBare && await new IndexFile(_repository.GitDirectory).IsDamagedAsync(_cancellationToken);
        var scan = await new LooseObjects(_repository.CommonDirectory).ScanAsync(_cancellationToken);
        var damaged = scan.Damaged.ToDictionary(file => file.Id, StringComparer.Ordinal);
        var idLength = Text(await RunAsync(["rev-parse", "--show-object-format"])) == "sha256" ? 64 : 40;

        var staged = _repository.IsBare || isIndexDamaged ? [] : TreeItem.ParseIndex((await RunAsync(["ls-files", "--stage", "-z"])).StandardOutput.Span);
        var directories = IndexTrees.Of(staged, idLength);
        foreach (var directory in directories)
        {
            _rebuilt[directory.Id] = directory;
        }

        Name(staged);
        var commits = await ReadRecordedCommitsAsync([.. staged.Count == 0 ? [] : new[] { directories[^1].Id }, .. scan.LastDirectories, .. damaged.Keys]);
        var head = await ReadHeadAsync();
        var needed = (await ReadBranchesAsync()).Concat(head is null ? [] : [head]).ToHashSet(StringComparer.Ordinal);
        await RebuildCommitsAsync(needed, damaged, commits);
        var isHeadWhole = head is null || await AddCommitAsync(head);
        foreach (var commit in _rebuilt.Values.Where(rebuilt => rebuilt.Type == CommitType && rebuilt.Id != head).ToList())
        {
            await AddCommitAsync(commit.Id);
        }

        needed.UnionWith(_named.Keys);
        needed.UnionWith(_rebuilt.Values.Where(rebuilt => rebuilt.Type == CommitType).Select(commit => commit.Id));
        var stored = await ReadStoredAsync(damaged.Keys.Concat(needed));
        var broken = damaged.Keys
            .Concat(needed.Where(id => !stored.ContainsKey(id) && !_repository.IsPartialClone))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var files = await FindFilesAsync([.. broken.Where(id => _named.TryGetValue(id, out var named) && named.Kind == BrokenObjectKind.File)], idLength);
        return new RepairFindings(
            await JudgeIndexAsync(isIndexDamaged, isHeadWhole),
            [
                .. broken
                    .Select(id => Describe(id, KindOf(id, needed, commits), damaged.GetValueOrDefault(id), stored, files, commits))
                    .OrderBy(step => step.Object.Kind)
                    .ThenBy(step => step.Object.Path, StringComparer.Ordinal)
                    .ThenBy(step => step.Object.Id, StringComparer.Ordinal),
            ],
            head is not null);
    }

    private BrokenObjectKind KindOf(string id, HashSet<string> needed, RecordedCommits commits) =>
        _named.TryGetValue(id, out var named) ? named.Kind
        : needed.Contains(id) || commits.SubjectOf(id) is not null ? BrokenObjectKind.Commit
        : _rebuilt.ContainsKey(id) ? BrokenObjectKind.Directory
        : BrokenObjectKind.Unknown;

    /// <summary>
    /// Makes the damaged and the missing commits again that a reflog has. The branches need only some of them, but a
    /// repair that was interrupted may have left out any.
    /// </summary>
    private async Task RebuildCommitsAsync(HashSet<string> needed, Dictionary<string, DamagedObject> damaged, RecordedCommits commits)
    {
        var recorded = commits.Ids.Take(MaxRecordedCommits).Concat(needed).ToHashSet(StringComparer.Ordinal);
        var stored = await ReadStoredAsync(recorded);
        foreach (var id in recorded.Where(id => !stored.ContainsKey(id)).Concat(damaged.Keys).Distinct(StringComparer.Ordinal))
        {
            if (await commits.FindAsync(id) is { } commit)
            {
                _rebuilt[id] = commit;
            }
        }
    }

    private RepairStep Describe(
        string id,
        BrokenObjectKind kind,
        DamagedObject? damaged,
        Dictionary<string, long> stored,
        Dictionary<string, (string Path, bool IsConverted)> files,
        RecordedCommits commits)
    {
        var path = _named.TryGetValue(id, out var named) ? named.Items[0].Path : null;
        var found = new BrokenObject(id, kind, path, kind == BrokenObjectKind.Commit ? commits.SubjectOf(id) : null, IsMissing: damaged is null, ObjectSource.None);

        // git reads a packed object first, and its size on the disk is another one than that of the damaged file.
        if (damaged is not null && stored.TryGetValue(id, out var size) && size != damaged.Length)
        {
            return new RepairStep(found with { Source = ObjectSource.Repository }, damaged);
        }

        if (files.TryGetValue(id, out var file))
        {
            return new RepairStep(found with { Path = file.Path, Source = ObjectSource.WorkingTree }, damaged, file.Path, file.IsConverted);
        }

        return _rebuilt.TryGetValue(id, out var rebuilt)
            ? new RepairStep(
                found with { Source = rebuilt.Type switch { CommitType => ObjectSource.Reflog, IndexTrees.Type => ObjectSource.Index, _ => ObjectSource.WorkingTree } },
                damaged,
                Rebuilt: rebuilt)
            : new RepairStep(found, damaged);
    }

    private async Task<IndexCondition> JudgeIndexAsync(bool isDamaged, bool isHeadWhole)
    {
        if (!isDamaged)
        {
            return IndexCondition.Whole;
        }

        if (await StatusService.DetectOperationAsync(_repository, _cancellationToken) is not (null or OperationInProgress.Bisect))
        {
            return IndexCondition.OperationInProgress;
        }

        var sparse = Text(await RunAsync(["config", "--get", "core.sparseCheckout"]));
        return RepositoryConfig.IsTrue(sparse) ? IndexCondition.SparseCheckout
            : isHeadWhole ? IndexCondition.Repairable
            : IndexCondition.HeadUnreadable;
    }

    /// <summary>The id that HEAD names, also when its commit is broken; <see langword="null"/> before the first commit.</summary>
    /// <exception cref="HeadUnreadableException">The current branch names no commit any more.</exception>
    private async Task<string?> ReadHeadAsync()
    {
        var head = Text(await RunAsync(["rev-parse", "--verify", "--quiet", "HEAD"]));
        return head.Length > 0 ? head
            : await UnreadableHead.FindAsync(_repository, _cancellationToken) is { } unreadable ? throw unreadable
            : null;
    }

    /// <summary>The ids that the branches name, also when their commits are broken.</summary>
    private async Task<string[]> ReadBranchesAsync() =>
        Text(await RunAsync(["for-each-ref", "--format=%(objectname)", "refs/heads/"])).Split('\n', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Notes all directories and files of a commit.</summary>
    /// <returns>Whether all its directories are there, or can be made again.</returns>
    private async Task<bool> AddCommitAsync(string id)
    {
        var content = _rebuilt.TryGetValue(id, out var rebuilt) ? Encoding.Latin1.GetString(rebuilt.Content.Span) : await ReadCommitAsync(id);
        return content is not null && await AddTreeAsync(new TreeItem(TreeItem.DirectoryMode, content.Split('\n')[0]["tree ".Length..], string.Empty));
    }

    private async Task<bool> AddTreeAsync(TreeItem tree)
    {
        Name([tree]);
        var all = await RunAsync(["ls-tree", "-r", "-t", "-z", tree.ObjectId]);
        if (all.ExitCode == 0)
        {
            Name(Below(tree, TreeItem.ParseTree(all.StandardOutput.Span)));
            return true;
        }

        var own = await RunAsync(["ls-tree", "-z", tree.ObjectId]);
        List<TreeItem> items;
        if (own.ExitCode == 0)
        {
            items = TreeItem.ParseTree(own.StandardOutput.Span);
        }
        else if (_rebuilt.TryGetValue(tree.ObjectId, out var rebuilt))
        {
            items = TreeItem.ParseContent(rebuilt.Content.Span, tree.ObjectId.Length);
        }
        else
        {
            return false;
        }

        var isWhole = true;
        foreach (var item in Below(tree, items))
        {
            if (item.IsDirectory)
            {
                isWhole &= await AddTreeAsync(item);
            }
            else
            {
                Name([item]);
            }
        }

        return isWhole;
    }

    private static List<TreeItem> Below(TreeItem tree, List<TreeItem> items) =>
        tree.Name.Length == 0 ? items : [.. items.Select(item => item with { Name = $"{tree.Name}/{item.Name}" })];

    private void Name(IEnumerable<TreeItem> items)
    {
        foreach (var item in items.Where(item => !item.IsSubmodule))
        {
            if (!_named.TryGetValue(item.ObjectId, out var named))
            {
                named = (item.IsDirectory ? BrokenObjectKind.Directory : BrokenObjectKind.File, []);
                _named.Add(item.ObjectId, named);
            }

            named.Items.Add(item);
        }
    }

    private async Task<string?> ReadCommitAsync(string id)
    {
        var commit = await RunAsync(["cat-file", CommitType, id]);
        return commit.ExitCode == 0 ? Encoding.Latin1.GetString(commit.StandardOutput.Span) : null;
    }

    /// <summary>The reflogs of HEAD and of the branches, with what else git keeps of the last commit.</summary>
    private async Task<RecordedCommits> ReadRecordedCommitsAsync(IReadOnlyList<string> trees)
    {
        var branches = Path.Combine(_repository.CommonDirectory, "logs", "refs", "heads");
        IEnumerable<string> logs =
        [
            Path.Combine(_repository.GitDirectory, "logs", "HEAD"),
            .. Directory.Exists(branches) ? Directory.EnumerateFiles(branches, "*", SearchOption.AllDirectories) : [],
        ];
        var moves = new List<ReflogEntry>();
        foreach (var log in logs)
        {
            moves.AddRange(ReflogParser.EntriesInFile(await ReadFileAsync(log)));
        }

        var message = Encoding.Latin1.GetString(await ReadFileAsync(Path.Combine(_repository.GitDirectory, "COMMIT_EDITMSG")));
        return new RecordedCommits(moves, message, trees, ReadCommitAsync);
    }

    private async Task<byte[]> ReadFileAsync(string file)
    {
        try
        {
            await using var stream = SharedFileReader.TryOpen(file);
            using var content = new MemoryStream();
            await (stream?.CopyToAsync(content, _cancellationToken) ?? Task.CompletedTask);
            return content.ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The bytes on the disk of the objects that git finds, by id.</summary>
    private async Task<Dictionary<string, long>> ReadStoredAsync(IEnumerable<string> ids)
    {
        using var input = new MemoryStream(Encoding.ASCII.GetBytes(string.Concat(ids.Distinct(StringComparer.Ordinal).Select(id => id + '\n'))));
        var result = await _repository.Runner.RunAsync(
            _repository.Request("cat-file", "--batch-check=%(objectname) %(objecttype) %(objectsize:disk)") with { StandardInput = input },
            _cancellationToken);

        // <id> SP <type> SP <size>, or <id> SP missing.
        return Encoding.ASCII.GetString(result.StandardOutput.Span)
            .Split('\n')
            .Select(line => line.Split(' '))
            .Where(fields => fields.Length == 3)
            .ToDictionary(fields => fields[0], fields => long.Parse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture), StringComparer.Ordinal);
    }

    /// <summary>Finds the files of the working tree that have the content of an object, as git stores them or as they are.</summary>
    private async Task<Dictionary<string, (string Path, bool IsConverted)>> FindFilesAsync(IReadOnlyList<string> ids, int idLength)
    {
        var found = new Dictionary<string, (string Path, bool IsConverted)>(StringComparer.Ordinal);
        if (_repository.WorkingTree is not { } workingTree)
        {
            return found;
        }

        var candidates = new List<(string Id, string Path, string Location)>();
        foreach (var (id, item) in ids.SelectMany(id => _named[id].Items.DistinctBy(item => item.Name).Select(item => (id, item))))
        {
            if (LocationOf(workingTree, item.Path) is not { } location)
            {
                continue;
            }

            if (new FileInfo(location).LinkTarget is { } target)
            {
                var link = RebuiltObject.Of("blob", Encoding.UTF8.GetBytes(OperatingSystem.IsWindows() ? target.Replace('\\', '/') : target), idLength);
                if (link.Id == id)
                {
                    _rebuilt[id] = link;
                }
            }
            else if (FileType.Of(location) == FileKind.Regular)
            {
                candidates.Add((id, item.Path, location));
            }
        }

        var converted = await HashAsync([.. candidates.Select(candidate => candidate.Path).Distinct(StringComparer.Ordinal)]);
        foreach (var (id, path, _) in candidates.Where(candidate => converted.GetValueOrDefault(candidate.Path) == candidate.Id))
        {
            found.TryAdd(id, (path, IsConverted: true));
        }

        foreach (var (id, path, location) in candidates.Where(candidate => !found.ContainsKey(candidate.Id)))
        {
            if (!found.ContainsKey(id) && await IdOfFileAsync(location, idLength) == id)
            {
                found.Add(id, (path, IsConverted: false));
            }
        }

        return found;
    }

    /// <summary>The ids that the files would get, by path. git stops at the first one that it cannot read, so it gets them one by one then.</summary>
    private async Task<Dictionary<string, string>> HashAsync(IReadOnlyList<string> files)
    {
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var batch in PathBatches.Split(files))
        {
            var hashed = await RunAsync(["hash-object", "--", .. batch]);
            if (hashed.ExitCode == 0)
            {
                foreach (var (file, id) in batch.Zip(Text(hashed).Split('\n')))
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

    private static string? LocationOf(string workingTree, string path)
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

    private async Task<string?> IdOfFileAsync(string location, int idLength)
    {
        try
        {
            return await FileObjectId.OfAsync(location, idLength, _cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private Task<GitResult> RunAsync(IReadOnlyList<string> arguments) =>
        _repository.Runner.RunAsync(_repository.Request(arguments) with { SuccessExitCodes = AnyExitCode }, _cancellationToken);

    private static string Text(GitResult result) => Encoding.UTF8.GetString(result.StandardOutput.Span).TrimEnd();
}
