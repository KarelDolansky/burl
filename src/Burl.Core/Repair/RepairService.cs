using System.Text;
using Burl.Core.Content;
using Burl.Core.Git;
using Burl.Core.Refs;
using Burl.Core.Repositories;
using Burl.Core.Storage;
using Burl.Core.Writing;
using Microsoft.Extensions.Options;

namespace Burl.Core.Repair;

/// <summary>
/// Repairs what a power failure damaged in a repository, from what is still on this computer. Files of the working tree
/// are only read. A damaged file leaves the repository after its copy is on the disk, and an object is taken for restored
/// only when git can read it and its content has the checksum that is its id.
/// </summary>
public sealed class RepairService(RepositoryWriter writer, RepairStore store, IOptions<RepairOptions> options)
{
    private const int MaxProblems = 200;

    /// <summary>What git adds to the name of a file for the lock of it.</summary>
    private const string LockEnd = ".lock";

    /// <summary>Another Burl may be using a file aside that is newer.</summary>
    private static readonly TimeSpan LeftOverAge = TimeSpan.FromDays(1);

    private static readonly IReadOnlySet<int> RefreshExitCodes = new HashSet<int> { 0, 1 };

    /// <summary>fsck adds up a number for each kind of problem.</summary>
    private static readonly IReadOnlySet<int> CheckExitCodes = Enumerable.Range(0, 129).ToHashSet();

    /// <summary>What fsck ends with when it only misses objects.</summary>
    private const int MissingObjectsExitCode = 2;

    /// <summary>
    /// Lines of fsck that name no problem (stable in the C locale), such as the one about a branch without commits. The
    /// empty directory is one that git knows without a file, but fsck looks for the file.
    /// </summary>
    private static readonly string[] HarmlessLines =
    [
        "notice: ",
        "warning: ",
        "hint: ",
        $"missing tree {FileObjectId.Of(IndexTrees.Type, [], 40)}",
        $"missing tree {FileObjectId.Of(IndexTrees.Type, [], 64)}",
    ];

    /// <summary>Finds what is damaged. It reads all objects that are in no pack, and changes nothing.</summary>
    /// <exception cref="RemoteRepositoryReadOnlyException">The repository was opened over SSH.</exception>
    /// <exception cref="HeadDamagedException">HEAD is damaged; <see cref="HeadRepair"/> writes it.</exception>
    /// <exception cref="ConfigDamagedException">The config is damaged.</exception>
    /// <exception cref="RefsDamagedException">Branches got lost with a damaged file.</exception>
    /// <exception cref="HeadUnreadableException">The current branch names no commit any more.</exception>
    public static async Task<RepairPlan> InspectAsync(RepositoryContext repository, CancellationToken cancellationToken) =>
        (await RepairInspector.InspectAsync(repository, cancellationToken)).Plan;

    /// <summary>Asks git whether everything is there that the branches, tags, stashes and reflogs need.</summary>
    /// <exception cref="RemoteRepositoryReadOnlyException">The repository was opened over SSH.</exception>
    public async Task<RepositoryCheck> CheckAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        RemoteRepositoryReadOnlyException.ThrowIfRemote(repository);
        var request = repository.Request("fsck", "--connectivity-only", "--name-objects", "--no-dangling", "--no-progress");
        var result = await repository.Runner.RunAsync(request with { SuccessExitCodes = CheckExitCodes, Timeout = options.Value.CheckTimeout }, cancellationToken);
        var problems = $"{result.StandardError}\n{Encoding.UTF8.GetString(result.StandardOutput.Span)}"
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !HarmlessLines.Any(start => line.StartsWith(start, StringComparison.Ordinal)))
            .ToList();

        // Some versions of git name an empty directory object and end with 0.
        return new RepositoryCheck(result.ExitCode is 0 or MissingObjectsExitCode && problems.Count == 0, [.. problems.Take(MaxProblems)], problems.Count);
    }

    /// <summary>
    /// Repairs what the user agreed to. It can be cancelled until the first damaged file is taken away. When it is
    /// interrupted later, the next inspection finds the rest.
    /// </summary>
    /// <exception cref="RepairOutdatedException">There is other damage than in the request.</exception>
    /// <exception cref="WritesNotAllowedException">The repository defines programs and is not trusted.</exception>
    /// <inheritdoc cref="InspectAsync"/>
    public Task<RepairResult> RepairAsync(RepositoryContext repository, RepairRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return writer.RunRepairAsync(
            repository,
            async (session, token) =>
            {
                var findings = await RepairInspector.InspectAsync(session.Repository, cancellationToken);
                EnsureIsAgreed(findings, request);
                return await RepairAsync(session, findings, cancellationToken, token);
            },
            cancellationToken);
    }

    /// <summary>
    /// Brings the damaged HEAD or index back. Restored objects stay: they are what they were before the damage. It starts
    /// no program of the repository, so it needs no trust.
    /// </summary>
    /// <param name="repository">The repository.</param>
    /// <param name="id">The id of the repair.</param>
    /// <param name="cancellationToken">Cancels it before a file is written.</param>
    /// <exception cref="RepairNotFoundException">No repair of this working tree has the id.</exception>
    /// <exception cref="RepairUndoConflictException">The files have changed since.</exception>
    /// <exception cref="RepositoryLockedException">Another git process holds one of them.</exception>
    public Task UndoAsync(RepositoryContext repository, string id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return writer.RunOnFilesAsync(
            repository,
            async token =>
            {
                var copies = await store.ReadAsync(id, repository.GitDirectory, token);
                var files = copies.Files.Where(file => file.Kind != DamagedFileKind.StoredObject).Select(file => (File: file, Location: LocationOf(repository, file.Kind))).ToList();
                foreach (var (file, location) in files)
                {
                    EnsureIsAsRepaired(copies, file, location);
                }

                foreach (var (file, location) in files)
                {
                    await LockedFile.ReplaceAsync(location, await store.ReadCopyAsync(copies, file, token), () => EnsureIsAsRepaired(copies, file, location), token);
                }

                return true;
            },
            cancellationToken);
    }

    private void EnsureIsAsRepaired(RepairCopies copies, RepairedFile file, string location)
    {
        if (file.After is null || RepairStore.HashOf(location) != file.After)
        {
            throw new RepairUndoConflictException(store.DirectoryOf(copies));
        }
    }

    private static string LocationOf(RepositoryContext repository, DamagedFileKind kind) =>
        Path.Combine(repository.GitDirectory, kind == DamagedFileKind.Head ? DamagedHeadFile.Name : IndexFile.Name);

    private static void EnsureIsAgreed(RepairFindings findings, RepairRequest request)
    {
        var agreed = request.Objects.ToHashSet(StringComparer.Ordinal);
        if (findings.Steps.Any(step => !agreed.Contains(step.Object.Id)) || (findings.Index != IndexCondition.Whole && request.Index != (findings.Index == IndexCondition.Repairable)))
        {
            throw new RepairOutdatedException();
        }
    }

    private async Task<RepairResult> RepairAsync(WriteSession session, RepairFindings findings, CancellationToken untilChanged, CancellationToken cancellationToken)
    {
        var repository = session.Repository;
        var damaged = findings.Steps.Where(step => step.DamagedFile is not null).Select(step => step.DamagedFile!).ToList();
        IReadOnlyList<(DamagedFileKind, string)> replaced =
        [
            .. findings.Index == IndexCondition.Repairable ? [(DamagedFileKind.Index, LocationOf(repository, DamagedFileKind.Index))] : Array.Empty<(DamagedFileKind, string)>(),
            .. damaged.Select(file => (DamagedFileKind.StoredObject, file.Location)),
        ];
        session.Space.AddStashed(findings.Steps.Where(step => step.File is not null).Select(step => step.File!), andBack: false);
        session.Space.EnsureEnough();
        var copies = replaced.Count > 0 ? await store.CreateAsync(repository.GitDirectory, replaced, untilChanged) : null;
        untilChanged.ThrowIfCancellationRequested();

        var git = new ObjectWriter(session);
        foreach (var file in damaged.Where(file => session.Objects.HasDamagedFile(file.Id)))
        {
            await git.TryAsync(
                () => file.WholeType is null
                    ? FileReplacement.RunAsync(() => Delete(file.Location), cancellationToken)
                    : LooseObjects.RewriteAsync(file, cancellationToken));
        }

        session.StoresBesideDamaged = true;
        await git.StoreAsync(findings.Steps, cancellationToken);

        // git would take the names in a damaged directory that is still there for those of the last commit.
        var isIndexRepaired = findings.Index == IndexCondition.Repairable
            && !findings.Steps.Any(step => step.Object.Kind != BrokenObjectKind.File && session.Objects.HasDamagedFile(step.Object.Id))
            && await RepairIndexAsync(session, findings.HasCommit, copies!, git, cancellationToken);
        var left = await RepairInspector.InspectAsync(repository, cancellationToken);
        var stored = await new ObjectBatch(repository, cancellationToken).FindWholeAsync([.. findings.Steps.Select(step => step.Object.Id)]);
        stored.ExceptWith(left.Steps.Select(step => step.Object.Id));

        return new RepairResult(
            copies?.Id,
            copies is null ? null : store.DirectoryOf(copies),
            copies is null ? null : store.KeptUntil(copies),
            isIndexRepaired,
            [.. findings.Steps.Select(step => step.Object).Where(found => stored.Contains(found.Id))],
            [.. findings.Steps.Select(step => step.Object).Where(found => !stored.Contains(found.Id))],
            left.Plan,
            git.Problem);
    }

    /// <summary>
    /// git has the read-only attribute on its objects, which stops their owner too on Windows. Elsewhere only the
    /// directory counts.
    /// </summary>
    private static void Delete(string location)
    {
        if (OperatingSystem.IsWindows() && File.Exists(location))
        {
            File.SetAttributes(location, FileAttributes.Normal);
        }

        File.Delete(location);
    }

    /// <summary>
    /// Writes the index from the last commit, without changing files, and notes the times of those that did not change. All of that
    /// happens in a file aside, which then replaces the damaged index at once. An index that another program has written meanwhile
    /// stays.
    /// </summary>
    private async Task<bool> RepairIndexAsync(WriteSession session, bool hasCommit, RepairCopies copies, ObjectWriter git, CancellationToken cancellationToken)
    {
        var index = LocationOf(session.Repository, DamagedFileKind.Index);
        var aside = Path.Combine(session.Repository.GitDirectory, $"{WriteCommandPolicy.IndexAsidePrefix}{Guid.NewGuid():N}");
        var damaged = ContentHash.Of(await store.ReadCopyAsync(copies, copies.Files.Single(file => file.Kind == DamagedFileKind.Index), cancellationToken));
        try
        {
            if (!await session.Repository.Index.IsDamagedAsync(cancellationToken)
                || !await git.TryAsync(["read-tree", WriteCommandPolicy.IndexOutput + aside, hasCommit ? "HEAD" : "--empty"], WriteInput.None, cancellationToken))
            {
                return false;
            }

            await git.TryAsync(["update-index", "-q", "--refresh"], WriteInput.None with { SuccessExitCodes = RefreshExitCodes, IndexFile = aside }, cancellationToken);
            var written = await File.ReadAllBytesAsync(aside, cancellationToken);
            await LockedFile.ReplaceAsync(index, written, EnsureIsStillDamaged, cancellationToken, File.GetLastWriteTimeUtc(aside));
            await git.TryAsync(() => store.CompleteAsync(copies, DamagedFileKind.Index, written, CancellationToken.None));
        }
        catch (RepairOutdatedException)
        {
            return false;
        }
        catch (Exception exception) when (exception is RepositoryLockedException or IOException or UnauthorizedAccessException)
        {
            git.Problem ??= exception.Message;
            return false;
        }
        finally
        {
            await git.TryAsync(() => FileReplacement.RunAsync(() => File.Delete(aside), CancellationToken.None));
            DeleteLeftOver(session.Repository.GitDirectory, copies.Created - LeftOverAge);
        }

        return !await session.Repository.Index.IsDamagedAsync(cancellationToken);

        void EnsureIsStillDamaged()
        {
            if (RepairStore.HashOf(index) != damaged)
            {
                throw new RepairOutdatedException();
            }
        }
    }

    /// <summary>Deletes the files aside of repairs that were interrupted, with git's locks of them.</summary>
    private static void DeleteLeftOver(string gitDirectory, DateTimeOffset before)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(gitDirectory, WriteCommandPolicy.IndexAsidePrefix + "*")
                .Where(file => WriteCommandPolicy.IsIndexAside(file.EndsWith(LockEnd, StringComparison.Ordinal) ? file[..^LockEnd.Length] : file))
                .Where(file => File.GetLastWriteTimeUtc(file) < before))
            {
                File.Delete(file);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The next repair tries again.
        }
    }

    /// <summary>Stores objects. One that git refuses does not stop the others: what is not stored is found afterwards.</summary>
    private sealed class ObjectWriter(WriteSession session)
    {
        /// <summary>What went wrong first.</summary>
        public string? Problem { get; set; }

        /// <summary>Changes a file. One that is held or protected does not stop the rest.</summary>
        public async Task TryAsync(Func<Task> change)
        {
            try
            {
                await change();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Problem ??= exception.Message;
            }
        }

        public async Task StoreAsync(IReadOnlyList<RepairStep> steps, CancellationToken cancellationToken)
        {
            foreach (var files in steps.Where(step => step.File is not null).GroupBy(step => step.IsConverted, step => step.File!))
            {
                string[] command = files.Key ? ["hash-object", "-w", "--stdin-paths"] : ["hash-object", "-w", "--no-filters", "--stdin-paths"];
                await StoreAsync(command, [.. files], cancellationToken);
            }

            foreach (var rebuilt in steps.Where(step => step.File is null && step.Rebuilt is not null).Select(step => step.Rebuilt!))
            {
                using var content = new MemoryStream(rebuilt.Content.ToArray());
                await TryAsync(["hash-object", "-w", "-t", rebuilt.Type, "--stdin"], WriteInput.None with { StandardInput = content }, cancellationToken);
            }
        }

        public async Task<bool> TryAsync(IReadOnlyList<string> command, WriteInput input, CancellationToken cancellationToken)
        {
            try
            {
                await session.RunAsync(command, input, cancellationToken);
                return true;
            }
            catch (Exception exception) when (exception is GitCommandFailedException { Signal: null } or RepositoryLockedException)
            {
                Problem ??= (exception as GitCommandFailedException)?.StandardError.Trim() is { Length: > 0 } error ? error : exception.Message;
                return false;
            }
        }

        /// <summary>git stops at the first file that it cannot read, so the files are given to it one by one then.</summary>
        private async Task StoreAsync(string[] command, IReadOnlyList<string> files, CancellationToken cancellationToken)
        {
            using var names = new MemoryStream(Encoding.UTF8.GetBytes(string.Concat(files.Select(file => Quote(file) + '\n'))));
            if (!await TryAsync(command, WriteInput.None with { StandardInput = names, WritesManyObjects = files.Count >= DiskFlush.ManyFiles }, cancellationToken) && files.Count > 1)
            {
                foreach (var file in files)
                {
                    await StoreAsync(command, [file], cancellationToken);
                }
            }
        }

        /// <summary>git takes one name per line, and one that starts with a quote for a C string.</summary>
        private static string Quote(string file) =>
            file[0] == '"' ? $"\"{file.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"" : file;
    }
}
