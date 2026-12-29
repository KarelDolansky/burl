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
/// <param name="SkippedFiles">The files of the working tree that were not looked at.</param>
internal sealed record RepairFindings(IndexCondition Index, IReadOnlyList<RepairStep> Steps, bool HasCommit, int SkippedFiles)
{
    public RepairPlan Plan => new(Index, [.. Steps.Select(step => step.Object)], SkippedFiles);
}

/// <summary>
/// Looks for damaged files in a repository and for what has their contents. It only reads. All objects with files of
/// their own are read, because a power failure damages the last written files, and packs are on the disk before git
/// uses them. Missing ones are looked for in the last commit and in the index only: <c>git fsck</c> finds the others.
/// </summary>
internal sealed class RepairInspector
{
    private const string CommitType = "commit";
    private const string BlobType = "blob";

    /// <summary>The last commits of the reflogs that are looked at. A power failure takes only what was just written.</summary>
    private const int MaxRecordedCommits = 1000;

    /// <summary>The commits whose directories are looked for in the working tree.</summary>
    private const int MaxSearches = 20;

    private static readonly IReadOnlySet<int> AnyExitCode = new HashSet<int> { 0, 1, 2, 128 };

    private readonly RepositoryContext _repository;
    private readonly CancellationToken _cancellationToken;
    private readonly int _idLength;

    /// <summary>The damaged files of objects, by id.</summary>
    private readonly Dictionary<string, DamagedObject> _damaged;

    /// <summary><see langword="null"/> in a bare repository.</summary>
    private readonly WorkingTreeFiles? _files;

    private readonly ObjectBatch _objects;
    private readonly StoredDirectories _directories;
    private readonly BorrowedObjects _borrowed;

    /// <summary>What was made again, by id.</summary>
    private readonly Dictionary<string, RebuiltObject> _rebuilt = new(StringComparer.Ordinal);

    /// <summary>The directories and files of the last commit and of the index, by id.</summary>
    private readonly Dictionary<string, (BrokenObjectKind Kind, List<TreeItem> Items)> _named = new(StringComparer.Ordinal);

    /// <summary>The commits and directories that git cannot read.</summary>
    private readonly HashSet<string> _unreadable = new(StringComparer.Ordinal);

    private int _searches;
    private SearchBudget _budget = new();

    private RepairInspector(RepositoryContext repository, IReadOnlyList<DamagedObject> damaged, int idLength, CancellationToken cancellationToken)
    {
        _repository = repository;
        _damaged = damaged.ToDictionary(file => file.Id, StringComparer.Ordinal);
        _idLength = idLength;
        _files = repository.WorkingTree is { } workingTree ? new WorkingTreeFiles(repository, workingTree, idLength, cancellationToken) : null;
        _objects = new ObjectBatch(repository, cancellationToken);
        _directories = new StoredDirectories(_objects, _damaged.ContainsKey, idLength, cancellationToken);
        _borrowed = new BorrowedObjects(repository.CommonDirectory);
        _cancellationToken = cancellationToken;
    }

    /// <exception cref="RemoteRepositoryReadOnlyException">The repository was opened over SSH.</exception>
    /// <exception cref="HeadDamagedException">HEAD is damaged; <see cref="HeadRepair"/> writes it.</exception>
    /// <exception cref="ConfigDamagedException">The config is damaged.</exception>
    /// <exception cref="RefsDamagedException">Branches got lost with a damaged file.</exception>
    public static async Task<RepairFindings> InspectAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        RemoteRepositoryReadOnlyException.ThrowIfRemote(repository);
        DamagedHeadFile.EnsureNone(new GitFolder(repository.CommandDirectory, repository.GitDirectory, repository.CommonDirectory));
        DamagedConfigFile.EnsureNone(repository);
        DamagedRefFiles.EnsureNone(repository);
        var scan = await new LooseObjects(repository.CommonDirectory).ScanAsync(cancellationToken);
        var format = await repository.Runner.RunAsync(repository.Request("rev-parse", "--show-object-format") with { SuccessExitCodes = AnyExitCode }, cancellationToken);
        return await new RepairInspector(repository, scan.Damaged, Text(format) == "sha256" ? 64 : 40, cancellationToken).InspectAsync(scan.LastDirectories);
    }

    private async Task<RepairFindings> InspectAsync(IReadOnlyList<string> lastDirectories)
    {
        foreach (var file in _damaged.Values.Where(file => file.WholeType is "tree" or CommitType))
        {
            AddWhole(file);
        }

        var isIndexDamaged = !_repository.IsBare && await new IndexFile(_repository.GitDirectory).IsDamagedAsync(_cancellationToken);
        string[] list = _repository.Capabilities.ListsSparseIndex ? ["ls-files", "--stage", "--sparse", "-z"] : ["ls-files", "--stage", "-z"];
        var staged = _repository.IsBare || isIndexDamaged ? [] : TreeItem.ParseIndex((await RunAsync(list)).StandardOutput.Span);
        var directories = IndexTrees.Of(staged, _idLength);
        foreach (var directory in directories)
        {
            _rebuilt.TryAdd(directory.Id, directory);
        }

        Name([.. staged, .. (await ReadTreesAsync(staged.FindAll(item => item.IsDirectory))).Items]);
        var commits = await ReadRecordedCommitsAsync([.. staged.Count == 0 ? [] : new[] { directories[^1].Id }, .. lastDirectories, .. _damaged.Keys]);
        var head = await ReadHeadAsync();
        var needed = (await ReadBranchesAsync()).Concat(head is null ? [] : [head]).ToHashSet(StringComparer.Ordinal);
        await RebuildCommitsAsync(needed, commits);
        _budget = new SearchBudget();
        await RebuildDirectoriesAsync(head);
        var headParts = head is null ? [] : await AddCommitAsync(head);
        foreach (var commit in _rebuilt.Values.Where(rebuilt => rebuilt.Type == CommitType && rebuilt.Id != head).ToList())
        {
            await AddCommitAsync(commit.Id);
        }

        await NameUnknownAsync(commits);
        needed.UnionWith(_named.Keys);
        needed.UnionWith(_rebuilt.Values.Where(rebuilt => rebuilt.Type == CommitType).Select(commit => commit.Id));
        var stored = await ReadStoredAsync(_damaged.Keys.Concat(needed));

        // git reads a packed object first, and its size on the disk is another one than that of the damaged file.
        var packed = _damaged.Values.Where(damaged => stored.TryGetValue(damaged.Id, out var size) && size != damaged.Length).Select(damaged => damaged.Id).ToHashSet(StringComparer.Ordinal);
        var whole = await _objects.FindWholeAsync([.. packed]);
        whole.UnionWith(_damaged.Keys.Where(id => !packed.Contains(id) && _borrowed.HasWhole(id)));
        packed.ExceptWith(whole);
        packed.UnionWith(_unreadable.Where(id => needed.Contains(id) && stored.ContainsKey(id) && !_damaged.ContainsKey(id)));
        var own = new LooseObjects(_repository.CommonDirectory);
        var borrowed = await _borrowed.FindDamagedAsync([.. needed.Where(id => !_damaged.ContainsKey(id) && !own.Contains(id))], _cancellationToken);
        var covered = await _objects.FindWholeAsync([.. borrowed.Where(file => stored.TryGetValue(file.Id, out var size) && size != file.Length).Select(file => file.Id)]);
        var broken = _damaged.Keys
            .Concat(needed.Where(id => !stored.ContainsKey(id) && !_repository.IsPartialClone))
            .Concat(packed)
            .Concat(borrowed.Select(file => file.Id).Except(covered))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var files = await FindFilesAsync([.. broken.Where(id => _named.TryGetValue(id, out var named) && named.Kind == BrokenObjectKind.File)]);
        var steps = broken
            .Select(id => Describe(id, KindOf(id, needed, commits), whole.Contains(id), packed.Contains(id), files, commits))
            .OrderBy(step => step.Object.Kind)
            .ThenBy(step => step.Object.Path, StringComparer.Ordinal)
            .ThenBy(step => step.Object.Id, StringComparer.Ordinal)
            .ToList();
        var lost = steps.Where(step => step.Object.Source == ObjectSource.None && _unreadable.Contains(step.Object.Id)).Select(step => step.Object.Id);
        return new RepairFindings(await JudgeIndexAsync(isIndexDamaged, isHeadWhole: headParts?.Intersect(lost).Any() == false), steps, head is not null, _files?.Skipped ?? 0);
    }

    /// <summary>Notes the content of a damaged file that has all of it, so that it can be read like any other.</summary>
    private void AddWhole(DamagedObject file)
    {
        using var content = new MemoryStream();
        try
        {
            if (LooseObjects.Unpack(file.Location, file.Id, content) is { } header)
            {
                _rebuilt.Add(file.Id, new RebuiltObject(file.Id, header.Type, content.ToArray().AsMemory(header.Length), ObjectSource.DamagedFile));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Another program has it open now, or it is gone.
        }
    }

    /// <summary>Looks in the working tree for damaged objects that nothing names, such as files of a commit that got lost.</summary>
    private async Task NameUnknownAsync(RecordedCommits commits)
    {
        var unknown = _damaged.Keys.Where(id => !_named.ContainsKey(id) && !_rebuilt.ContainsKey(id) && commits.SubjectOf(id) is null).ToHashSet(StringComparer.Ordinal);
        if (unknown.Count > 0 && _files is not null)
        {
            Name((await _files.ReadAsync([])).Where(item => unknown.Contains(item.ObjectId)));
        }
    }

    private BrokenObjectKind KindOf(string id, HashSet<string> needed, RecordedCommits commits) =>
        _named.TryGetValue(id, out var named) ? named.Kind
        : needed.Contains(id) || commits.SubjectOf(id) is not null ? BrokenObjectKind.Commit
        : _rebuilt.ContainsKey(id) ? BrokenObjectKind.Directory
        : _damaged.TryGetValue(id, out var damaged) && damaged.WholeType == BlobType ? BrokenObjectKind.File
        : BrokenObjectKind.Unknown;

    /// <summary>
    /// Makes the damaged and the missing commits again that a reflog has. The branches need only some of them, but a
    /// repair that was interrupted may have left out any.
    /// </summary>
    private async Task RebuildCommitsAsync(HashSet<string> needed, RecordedCommits commits)
    {
        var recorded = commits.Ids.Take(MaxRecordedCommits).Concat(needed).ToHashSet(StringComparer.Ordinal);
        var stored = await ReadStoredAsync(recorded);
        foreach (var id in recorded.Where(id => !stored.ContainsKey(id)).Concat(_damaged.Keys).Distinct(StringComparer.Ordinal))
        {
            if (!_rebuilt.ContainsKey(id) && await commits.FindAsync(id) is { } commit)
            {
                _rebuilt[id] = commit;
            }
        }
    }

    /// <summary>Makes the directories of the last commits again that neither git nor the index has.</summary>
    private async Task RebuildDirectoriesAsync(string? head)
    {
        // The oldest first: the next one has what the one before it had.
        var commits = _rebuilt.Values.Where(rebuilt => rebuilt.Type == CommitType).Select(commit => commit.Id).Prepend(head).OfType<string>();
        foreach (var id in commits.Distinct(StringComparer.Ordinal).Take(MaxSearches).Reverse().ToList())
        {
            if (await ReadAnyCommitAsync(id) is { } content && CommitHeaders.Parse(content) is var commit && await ReadTreesAsync([RootOf(commit.Tree)]) is { IsWhole: false } tree)
            {
                var directories = tree.Items.Where(item => item.IsDirectory).Select(item => item.ObjectId).Append(commit.Tree).ToHashSet(StringComparer.Ordinal);
                await FindTreeAsync(CommitHeaders.TreesFromAsync(commit.Parent, _idLength, ReadAnyCommitAsync), directories.Contains);
            }
        }
    }

    /// <summary>
    /// Looks for the directories of a commit in the working tree: a power failure right after a commit takes all that the
    /// commit has written. When the files of the commit before cannot be read, an older one still says what has not changed.
    /// </summary>
    /// <param name="before">The root directories of the commits before, the nearest first.</param>
    /// <param name="isWanted">Whether a directory with an id is one of the commit.</param>
    /// <returns>The first one that is; <see langword="null"/> when none was found.</returns>
    private async Task<string?> FindTreeAsync(IAsyncEnumerable<string> before, Func<string, bool> isWanted)
    {
        if (_files is null || _repository.IsPartialClone || _searches++ >= MaxSearches)
        {
            return null;
        }

        var items = new List<TreeItem>();
        await foreach (var tree in before.WithCancellation(_cancellationToken))
        {
            (items, _) = await ReadTreesAsync([RootOf(tree)]);
            if (EntriesOf(tree) is not null)
            {
                break;
            }
        }

        var found = DirectorySearch.Find(items, await _files.ReadAsync(items.FindAll(item => !item.IsDirectory)), id => _damaged.ContainsKey(id) || isWanted(id), _damaged.Keys, _idLength, _budget, _cancellationToken);
        foreach (var directory in found)
        {
            _rebuilt.TryAdd(directory.Id, directory);
        }

        return found.Select(directory => directory.Id).FirstOrDefault(isWanted);
    }

    private RepairStep Describe(
        string id,
        BrokenObjectKind kind,
        bool isWholeElsewhere,
        bool isPacked,
        Dictionary<string, (string Path, bool IsConverted)> files,
        RecordedCommits commits)
    {
        var damaged = _damaged.GetValueOrDefault(id);
        var path = _named.TryGetValue(id, out var named) ? named.Items[0].Path : null;
        var lender = _borrowed.DirectoryWithDamaged(id);
        var found = new BrokenObject(id, kind, path, kind == BrokenObjectKind.Commit ? commits.SubjectOf(id) : null, IsMissing: damaged is null, ObjectSource.None, lender, isPacked && lender is null);
        if (damaged?.WholeType is not null || isWholeElsewhere)
        {
            var source = damaged?.WholeType is null ? ObjectSource.Repository : ObjectSource.DamagedFile;
            return new RepairStep(found with { Source = source, BorrowedFrom = null, IsInDamagedPack = false }, damaged);
        }

        // git stores nothing again that it has, also when it cannot read it.
        if (isPacked || lender is not null)
        {
            return new RepairStep(found, damaged);
        }

        if (files.TryGetValue(id, out var file))
        {
            return new RepairStep(found with { Path = file.Path, Source = ObjectSource.WorkingTree }, damaged, file.Path, file.IsConverted);
        }

        return _rebuilt.TryGetValue(id, out var rebuilt)
            ? new RepairStep(
                found with { Source = rebuilt.Source },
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
    /// <returns>The ids of the commit and its directories; <see langword="null"/> when not all have a content that is known.</returns>
    private async Task<List<string>?> AddCommitAsync(string id)
    {
        if (await ReadAnyCommitAsync(id) is not { } commit)
        {
            return null;
        }

        var root = RootOf(CommitHeaders.Parse(commit).Tree);
        var (items, isWhole) = await ReadTreesAsync([root]);
        Name([root, .. items]);
        return isWhole ? [id, root.ObjectId, .. items.Where(item => item.IsDirectory).Select(item => item.ObjectId)] : null;
    }

    /// <summary>A commit that git can read, or one that was made again.</summary>
    private async Task<string?> ReadAnyCommitAsync(string id) =>
        _rebuilt.TryGetValue(id, out var rebuilt) ? Encoding.Latin1.GetString(rebuilt.Content.Span) : await ReadCommitAsync(id);

    private static TreeItem RootOf(string tree) => new(TreeItem.DirectoryMode, tree, string.Empty);

    /// <summary>All directories and files below some directories, as far as they are there or can be made again.</summary>
    private async Task<(List<TreeItem> Items, bool IsWhole)> ReadTreesAsync(List<TreeItem> directories)
    {
        var read = new List<TreeItem>();
        var isWhole = true;
        for (var level = directories; level.Count > 0;)
        {
            await _directories.ReadAsync(level.Select(directory => directory.ObjectId));
            _unreadable.UnionWith(level.Select(directory => directory.ObjectId).Where(id => _directories[id] is null));
            var below = new List<TreeItem>();
            foreach (var directory in level)
            {
                if (EntriesOf(directory.ObjectId) is { } entries)
                {
                    below.AddRange(directory.Name.Length == 0 ? entries : entries.Select(entry => entry with { Name = $"{directory.Name}/{entry.Name}" }));
                }
                else
                {
                    isWhole = false;
                }
            }

            read.AddRange(below);
            level = below.FindAll(item => item.IsDirectory);
        }

        return (read, isWhole);
    }

    private IReadOnlyList<TreeItem>? EntriesOf(string directory) =>
        _directories[directory] ?? (_rebuilt.TryGetValue(directory, out var rebuilt) ? TreeItem.ParseContent(rebuilt.Content.Span, _idLength) : null);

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
        if (commit.ExitCode == 0)
        {
            return Encoding.Latin1.GetString(commit.StandardOutput.Span);
        }

        _unreadable.Add(id);
        return null;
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
        return new RecordedCommits(moves, message, trees, ReadCommitAsync, FindTreeAsync);
    }

    private async Task<byte[]> ReadFileAsync(string file)
    {
        try
        {
            // To open a pipe would wait for a writer. It has no length.
            await using var stream = new FileInfo(file) is { Exists: true, Length: > 0 } ? SharedFileReader.TryOpen(file) : null;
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
    private async Task<Dictionary<string, (string Path, bool IsConverted)>> FindFilesAsync(IReadOnlyList<string> ids)
    {
        var found = new Dictionary<string, (string Path, bool IsConverted)>(StringComparer.Ordinal);
        if (_files is null)
        {
            return found;
        }

        var candidates = new List<(string Id, string Path, string Location)>();
        foreach (var (id, item) in ids.SelectMany(id => _named[id].Items.DistinctBy(item => item.Name).Select(item => (id, item))))
        {
            if (_files.LocationOf(item.Path) is not { } location)
            {
                continue;
            }

            if (_files.LinkAt(location) is { } link)
            {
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

        var converted = await _files.HashAsync([.. candidates.Select(candidate => candidate.Path).Distinct(StringComparer.Ordinal)]);
        foreach (var (id, path, _) in candidates.Where(candidate => converted.GetValueOrDefault(candidate.Path) == candidate.Id))
        {
            found.TryAdd(id, (path, IsConverted: true));
        }

        foreach (var (id, path, location) in candidates.Where(candidate => !found.ContainsKey(candidate.Id)))
        {
            if (!found.ContainsKey(id) && await _files.IdOfAsync(location) == id)
            {
                found.Add(id, (path, IsConverted: false));
            }
        }

        return found;
    }

    private Task<GitResult> RunAsync(IReadOnlyList<string> arguments) =>
        _repository.Runner.RunAsync(_repository.Request(arguments) with { SuccessExitCodes = AnyExitCode }, _cancellationToken);

    private static string Text(GitResult result) => Encoding.UTF8.GetString(result.StandardOutput.Span).TrimEnd();
}
