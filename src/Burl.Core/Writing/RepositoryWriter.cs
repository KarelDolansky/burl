using System.Collections.Concurrent;
using Burl.Core.Committing;
using Burl.Core.Git;
using Burl.Core.Refs;
using Burl.Core.Repositories;
using Burl.Core.Storage;
using Burl.Core.Trust;
using Microsoft.Extensions.Options;

namespace Burl.Core.Writing;

/// <summary>
/// Runs operations that change a repository: one at a time per repository (all worktrees share refs), and only when
/// the repository, as it is at that moment, allows writes (<see cref="TrustAssessment.AllowsWrites"/>). Hooks added or
/// trust revoked since the repository was opened are seen before the next write.
/// </summary>
public sealed class RepositoryWriter(RepositoryTrust trust, IFreeSpace freeSpace, IOptions<GitOptions> options)
{
    private readonly ConcurrentDictionary<string, RepositoryGate> _gates = new(StringComparer.Ordinal);

    /// <summary>Whose turn it is to change files (<see cref="WorkingTreeHold"/>), by the git directory of the working tree.</summary>
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _workingTrees = new(StringComparer.Ordinal);

    /// <summary>The indexes of the same working trees.</summary>
    private readonly ConcurrentDictionary<string, IndexLock> _indexes = new(StringComparer.Ordinal);

    /// <summary>What is known of the objects, by the directory that the worktrees share.</summary>
    private readonly ConcurrentDictionary<string, LooseObjects> _objects = new(StringComparer.Ordinal);

    private readonly SettingsHold _settings = new();

    /// <summary>
    /// Runs a local write. It is cancellable only until it starts: git stopped in the middle would leave its lock file
    /// and half of its changes behind, so <paramref name="write"/> gets a token that is never cancelled.
    /// </summary>
    /// <exception cref="WritesNotAllowedException">The repository defines programs and is not trusted.</exception>
    /// <exception cref="RemoteRepositoryReadOnlyException">The repository was opened over SSH.</exception>
    /// <exception cref="GitRefusedException">A git command failed and <paramref name="write"/> did not explain it better.</exception>
    /// <exception cref="GitStoppedException">git ended in the middle of its work.</exception>
    /// <exception cref="FilesNotWrittenException">git could not replace, delete or filter files; the change is made, or it stopped part way.</exception>
    /// <exception cref="ChangesPutAsideException">git put the local changes aside and did not bring them back; they are in a stash.</exception>
    /// <exception cref="BinaryAsTextException">git brought them back with other bytes in binary files; a stash has them as they were.</exception>
    public Task<T> RunAsync<T>(
        RepositoryContext repository,
        Func<WriteSession, CancellationToken, Task<T>> write,
        CancellationToken cancellationToken) =>
        RunCoreAsync(repository, write, WriteStart.WithIndex, cancellationToken, CancellationToken.None);

    /// <inheritdoc cref="RunAsync{T}"/>
    public Task RunAsync(RepositoryContext repository, Func<WriteSession, CancellationToken, Task> write, CancellationToken cancellationToken) =>
        RunAsync(repository, WithoutResult(write), cancellationToken);

    /// <summary>Runs a local write that changes only refs, so it does not wait for another program that uses the index.</summary>
    /// <inheritdoc cref="RunAsync{T}"/>
    public Task RunOnRefsAsync(RepositoryContext repository, Func<WriteSession, CancellationToken, Task> write, CancellationToken cancellationToken) =>
        RunCoreAsync(repository, WithoutResult(write), WriteStart.OnRefs, cancellationToken, CancellationToken.None);

    /// <summary>Runs a change of the repository's config, for which neither the index nor the files matter.</summary>
    /// <inheritdoc cref="RunAsync{T}"/>
    /// <exception cref="RepositoryLockedException">A write ran in the repository for longer than <see cref="GitOptions.RunningWritesWait"/>.</exception>
    internal async Task<T> RunOnConfigAsync<T>(RepositoryContext repository, Func<IGitRunner, CancellationToken, Task<T>> change, CancellationToken cancellationToken)
    {
        var isStarted = false;
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        patience.CancelAfter(options.Value.RunningWritesWait);
        try
        {
            return await RunCoreAsync(repository, ChangeAsync, WriteStart.OnRefs, patience.Token, CancellationToken.None);
        }
        catch (OperationCanceledException) when (!isStarted && !cancellationToken.IsCancellationRequested)
        {
            throw new RepositoryLockedException(
                "Nothing was changed, because Burl is still writing in this repository, for example a pull or a commit with hooks. Try again when that has finished.");
        }

        Task<T> ChangeAsync(WriteSession session, CancellationToken token)
        {
            isStarted = true;
            return change(RunnerOf(repository), token);
        }
    }

    /// <summary>Runs a local write that repairs the repository, so it starts also when the index is damaged.</summary>
    /// <inheritdoc cref="RunAsync{T}"/>
    internal Task<T> RunRepairAsync<T>(RepositoryContext repository, Func<WriteSession, CancellationToken, Task<T>> write, CancellationToken cancellationToken) =>
        RunCoreAsync(repository, write, WriteStart.OnDamagedIndex, cancellationToken, CancellationToken.None);

    /// <summary>
    /// Runs a write that waits for another machine (a fetch, pull or push) and stays cancellable all the time. Files are
    /// saved beside it until it calls <see cref="WriteSession.HoldWorkingTreeAsync"/>.
    /// </summary>
    /// <inheritdoc cref="RunAsync{T}"/>
    public async Task<T> RunNetworkAsync<T>(
        RepositoryContext repository,
        Func<WriteSession, CancellationToken, Task<T>> write,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var gate = GateOf(repository);
        await gate.EnterNetworkAsync(cancellationToken);
        try
        {
            return await RunCoreAsync(repository, write, WriteStart.OnNetwork, cancellationToken, cancellationToken);
        }
        finally
        {
            gate.LeaveNetwork();
        }
    }

    /// <inheritdoc cref="RunNetworkAsync{T}"/>
    public Task RunNetworkAsync(RepositoryContext repository, Func<WriteSession, CancellationToken, Task> write, CancellationToken cancellationToken) =>
        RunNetworkAsync(repository, WithoutResult(write), cancellationToken);

    /// <summary>
    /// Runs a fetch nobody waits for. It gives way to the user's own fetch, pull and push: it does not start while one
    /// runs, and it is cancelled when one starts. Local writes run beside it, so a slow remote never holds up a commit;
    /// <paramref name="write"/> must therefore change nothing but refs of remotes, which git locks itself.
    /// </summary>
    /// <returns>Whether it ran to its end.</returns>
    /// <inheritdoc cref="RunAsync{T}"/>
    public async Task<bool> RunInBackgroundAsync(
        RepositoryContext repository,
        Func<WriteSession, CancellationToken, Task> write,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(write);
        RemoteRepositoryReadOnlyException.ThrowIfRemote(repository);

        var gate = GateOf(repository);
        if (gate.TryStartBackground(cancellationToken) is not { } run)
        {
            return false;
        }

        try
        {
            var session = SessionOf(repository, files: null);
            await PrepareAsync(session, run.Token);
            await write(session, run.Token);
            return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && run.Token.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            await gate.EndBackgroundAsync(run);
        }
    }

    /// <summary>
    /// Runs a change of files that git takes no part in, such as a save, after the writes that change files of the same
    /// working tree. It starts no program of the repository, so it needs no trust.
    /// </summary>
    /// <param name="repository">A repository with a working tree.</param>
    /// <param name="change">The change.</param>
    /// <param name="cancellationToken">Cancels the wait and the change.</param>
    /// <exception cref="RemoteRepositoryReadOnlyException">The repository was opened over SSH.</exception>
    /// <exception cref="RepositoryLockedException">Another git process holds the index, so it may be changing files.</exception>
    public async Task<T> RunOnFilesAsync<T>(RepositoryContext repository, Func<CancellationToken, Task<T>> change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(change);
        RemoteRepositoryReadOnlyException.ThrowIfRemote(repository);

        using var files = HoldOf(repository);
        await files.TakeAsync(cancellationToken);
        using var settings = await _settings.KeepAsync(cancellationToken);
        await IndexOf(repository).EnsureFreeAsync(cancellationToken);
        return await change(cancellationToken);
    }

    /// <summary>
    /// Runs a change of the settings for all repositories, while no write and no save runs in any of them. A fetch in the background
    /// changes no files, so it goes on.
    /// </summary>
    /// <param name="change">The change; it gets a token that is never cancelled, because stopping it would leave a lock file behind.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <exception cref="RepositoryLockedException">There were writes for longer than <see cref="GitOptions.RunningWritesWait"/>.</exception>
    internal async Task<T> RunOnUserConfigAsync<T>(Func<CancellationToken, Task<T>> change, CancellationToken cancellationToken)
    {
        using var hold = await _settings.TryChangeAsync(options.Value.RunningWritesWait, cancellationToken)
            ?? throw new RepositoryLockedException(
                "Nothing was changed, because Burl is still writing in a repository, for example a pull or a commit with hooks, and git would take the new setting in the middle of it. Try again when that has finished.");
        return await change(CancellationToken.None);
    }

    /// <summary>Whether a write or a save of this application is changing files of the working tree now.</summary>
    public bool IsChangingFiles(RepositoryContext repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return _workingTrees.TryGetValue(repository.GitDirectory, out var turn) && turn.CurrentCount == 0;
    }

    /// <summary>
    /// Waits for the running writes, saves and changes of settings and lets no other start in their repositories. For the end of the
    /// application, once it takes no more requests.
    /// </summary>
    public async Task CompleteAsync()
    {
        await Task.WhenAll(_gates.Values.Select(gate => gate.Writes.WaitAsync()));
        await Task.WhenAll(_workingTrees.Values.Select(turn => turn.WaitAsync()));
        await _settings.TryChangeAsync(Timeout.InfiniteTimeSpan, CancellationToken.None);
    }

    private async Task<T> RunCoreAsync<T>(
        RepositoryContext repository,
        Func<WriteSession, CancellationToken, Task<T>> write,
        WriteStart start,
        CancellationToken untilStarted,
        CancellationToken whileRunning)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(write);
        RemoteRepositoryReadOnlyException.ThrowIfRemote(repository);

        var writes = GateOf(repository).Writes;
        await writes.WaitAsync(untilStarted);
        using var files = HoldOf(repository);
        var session = SessionOf(repository, files);
        T result;
        try
        {
            using var settings = await _settings.KeepAsync(untilStarted);
            if (start != WriteStart.OnNetwork)
            {
                await files.TakeAsync(untilStarted);
            }

            var index = start switch
            {
                WriteStart.WithIndex => session.BeginAsync(untilStarted),
                WriteStart.OnDamagedIndex => session.WaitUntilIsStillAsync(untilStarted),
                _ => Task.CompletedTask,
            };
            await Task.WhenAll(PrepareAsync(session, untilStarted), index);
            result = await write(session, whileRunning);
        }
        catch (Exception exception) when (session.NotPutBack is not null)
        {
            throw new MarkedFilesResetException(session.NotPutBack, ReasonOf(session, repository, exception) ?? exception);
        }
        catch (Exception exception) when (ReasonOf(session, repository, exception) is { } reason)
        {
            throw reason;
        }
        finally
        {
            writes.Release();
        }

        if (session.PutAside is { } changes)
        {
            throw changes.ToException(repository, inner: null);
        }

        return session.NotWritten is { } output ? throw FilesNotWrittenException.Of(output, failure: null) : result;
    }

    /// <summary>What the user is told instead of a failure; null when the failure says it itself.</summary>
    private static Exception? ReasonOf(WriteSession session, RepositoryContext repository, Exception exception)
    {
        var stopped = StoppedIn(exception);
        if (session.PutAside is { } changes)
        {
            return changes.ToException(repository, stopped ?? exception);
        }

        return (stopped, session.NotWritten, exception) switch
        {
            ({ }, _, _) => stopped,
            (_, { } output, GitCommandFailedException or GitRefusedException) => FilesNotWrittenException.Of(output, exception),
            (_, _, GitCommandFailedException failed) => new GitRefusedException(failed.StandardError.Trim(), failed),
            _ => null,
        };
    }

    /// <summary>A command that did not come to its end has said nothing about it, and what it has said is not the reason.</summary>
    /// <returns><see langword="null"/> when git ended by itself.</returns>
    private static GitStoppedException? StoppedIn(Exception exception)
    {
        var failure = exception is GitRefusedException or CommitRefusedException ? exception.InnerException : exception;
        return failure is GitCommandFailedException { Signal: { } signal } failed
            ? new GitStoppedException(
                $"{failed.Command} ended before it was done (signal {signal}): it crashed, or the system or another program stopped it.{(WriteSession.ChangesFiles(failed.Command) ? " " + WriteSession.HalfDone : string.Empty)}",
                failed)
            : null;
    }

    private RepositoryGate GateOf(RepositoryContext repository) => _gates.GetOrAdd(repository.CommonDirectory, _ => new RepositoryGate());

    private WriteSession SessionOf(RepositoryContext repository, WorkingTreeHold? files) =>
        new(repository, RunnerOf(repository), options.Value.CheckFreeSpace ? freeSpace : null, IndexOf(repository), ObjectsOf(repository), PrepareAsync)
        {
            WorkingTree = files,
        };

    private BoundedGitRunner RunnerOf(RepositoryContext repository) =>
        new(trust.BaseRunner, RepositorySearchEnd.Of(repository.CommandDirectory, repository.GitDirectory));

    private IndexLock IndexOf(RepositoryContext repository) =>
        _indexes.GetOrAdd(repository.GitDirectory, directory => new IndexLock(directory, options.Value));

    private LooseObjects ObjectsOf(RepositoryContext repository) =>
        _objects.GetOrAdd(repository.CommonDirectory, directory => new LooseObjects(directory));

    private WorkingTreeHold HoldOf(RepositoryContext repository) =>
        new(_workingTrees.GetOrAdd(repository.GitDirectory, _ => new SemaphoreSlim(1, 1)));

    /// <summary>Reads the config as it is now: whether it allows writes, how they reach the disk, and which files and filters they need.</summary>
    private async Task PrepareAsync(WriteSession session, CancellationToken cancellationToken)
    {
        var repository = session.Repository;
        DamagedConfigFile.EnsureNone(repository);
        DamagedRefFiles.EnsureNone(repository);
        var config = await RepositoryConfig.ReadAsync(RunnerOf(repository), repository.CommandDirectory, cancellationToken);
        var assessment = await trust.AssessAsync(repository.CommandDirectory, repository.GitDirectory, repository.CommonDirectory, config, cancellationToken);
        if (!assessment.AllowsWrites)
        {
            throw new WritesNotAllowedException(assessment);
        }

        var objects = Path.Combine(repository.CommonDirectory, LooseObjects.DirectoryName);
        session.Durability = Durability.Of(config, repository.Capabilities, DiskFlush.CanFlushAsAWhole(objects));
        session.RequiredFilters = RequiredFilters.Of(config);
        session.LineEndings = LineEndingSettings.Of(config, OperatingSystem.IsWindows());
        session.HasLinksAsFiles = !(RepositoryConfig.Find(config, "core.symlinks") ?? !OperatingSystem.IsWindows());
        session.IgnoresCase = RepositoryConfig.IsSet(config, "core.ignorecase");
        session.IsSparse = RepositoryConfig.IsSet(config, "core.sparsecheckout");
    }

    /// <summary>What a write waits for before it looks at the repository.</summary>
    private enum WriteStart
    {
        /// <summary>Its turn to change files, and other programs that use the index.</summary>
        WithIndex,

        /// <summary>The same, and the index may be damaged.</summary>
        OnDamagedIndex,

        /// <summary>Its turn to change files.</summary>
        OnRefs,

        /// <summary>Nothing: it takes its turn when it has the data.</summary>
        OnNetwork,
    }

    private static Func<WriteSession, CancellationToken, Task<bool>> WithoutResult(Func<WriteSession, CancellationToken, Task> write)
    {
        ArgumentNullException.ThrowIfNull(write);
        return async (session, token) =>
        {
            await write(session, token);
            return true;
        };
    }
}
