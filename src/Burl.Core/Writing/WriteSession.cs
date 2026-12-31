using System.Collections.Frozen;
using System.Text;
using Burl.Core.Branches;
using Burl.Core.Committing;
using Burl.Core.Git;
using Burl.Core.Parsing;
using Burl.Core.Repositories;
using Burl.Core.Storage;

namespace Burl.Core.Writing;

/// <summary>
/// One write operation in progress: runs write commands in the repository with the runner that applies no read
/// overrides, waits a moment for another process that uses the index, and reports git's lock files as
/// <see cref="RepositoryLockedException"/>.
/// </summary>
public sealed class WriteSession
{
    private static readonly IReadOnlySet<int> ResolveExitCodes = new HashSet<int> { 0, 1 };

    /// <summary>The commands that write files of the working tree, and leave some of them written when they are stopped.</summary>
    private static readonly FrozenSet<string> FileCommands = FrozenSet.Create(
        StringComparer.Ordinal, "checkout", "cherry-pick", "merge", "rebase", "reset", "restore", "revert", "stash", "switch");

    /// <summary>The commands that move HEAD or the branch it is on.</summary>
    private static readonly FrozenSet<string> HeadCommands = FrozenSet.Create(
        StringComparer.Ordinal, "checkout", "cherry-pick", "commit", "merge", "rebase", "reset", "revert", "switch", "symbolic-ref");

    /// <summary>What to do after a command that was stopped while it changed files.</summary>
    internal const string HalfDone = "Some files may have their new content already and look like changes of yours: discard the changes you did not make, then try again.";

    /// <param name="command">A git command line, as a <see cref="GitCommandFailedException"/> names it.</param>
    internal static bool ChangesFiles(string command) => command.Split(' ') is ["git", _, ..] words && ChangesFiles(words[1..]);

    private static bool ChangesFiles(IReadOnlyList<string> arguments) => FileCommands.Contains(arguments[0]) && arguments is not ["stash", "create" or "drop" or "store", ..];

    /// <summary>The list of stashes depends neither on the index nor on HEAD, and the place of a stash in it changes with time.</summary>
    private static bool ChangesOnlyStashList(IReadOnlyList<string> arguments) => arguments is ["stash", "drop" or "store", ..];

    private readonly RepositoryContext _repository;
    private readonly IGitRunner _runner;
    private readonly IndexLock _index;
    private readonly Func<WriteSession, CancellationToken, Task> _prepare;

    /// <param name="repository">The repository.</param>
    /// <param name="runner">Runs git without the read overrides.</param>
    /// <param name="freeSpace">The free space of the disk; null when it does not matter.</param>
    /// <param name="index">The index of the working tree.</param>
    /// <param name="objects">The objects that are in no pack.</param>
    /// <param name="prepare">Reads the config as it is now, for the properties of the session that come from it.</param>
    internal WriteSession(
        RepositoryContext repository,
        IGitRunner runner,
        IFreeSpace? freeSpace,
        IndexLock index,
        LooseObjects objects,
        Func<WriteSession, CancellationToken, Task> prepare)
    {
        _repository = repository;
        _runner = runner;
        _index = index;
        _prepare = prepare;
        Objects = objects;
        Space = new DiskSpace(repository, freeSpace);
    }

    public RepositoryContext Repository => _repository;

    /// <summary>What HEAD named before the write looked at anything; null when it does not matter.</summary>
    internal HeadPosition? Head { get; private set; }

    /// <summary>The turn to change files; null for a write that changes none.</summary>
    internal WorkingTreeHold? WorkingTree { get; init; }

    /// <summary>How the commands make sure that what they wrote is on the disk.</summary>
    internal Durability Durability { get; set; } = Durability.AsConfigured;

    /// <summary>What the write puts on the disk.</summary>
    internal DiskSpace Space { get; }

    /// <summary>The objects that are in no pack.</summary>
    internal LooseObjects Objects { get; }

    /// <summary>
    /// Damaged objects do not stop the write. Only a repair sets it: it reads everything again that it has stored, so it knows
    /// what git took for stored.
    /// </summary>
    internal bool StoresBesideDamaged { get; set; }

    /// <summary>The filters that must work before a command changes files.</summary>
    internal RequiredFilters RequiredFilters { get; set; } = RequiredFilters.None;

    /// <summary>How git converts the line endings of texts.</summary>
    internal LineEndingSettings LineEndings { get; set; } = LineEndingSettings.Default;

    /// <summary>The working tree has links as text files with the path that they lead to.</summary>
    internal bool HasLinksAsFiles { get; set; }

    /// <summary>git takes names that differ only in the case of the letters A to Z for the same.</summary>
    internal bool IgnoresCase { get; set; }

    /// <summary>The working tree has only the files that the rules of <c>git sparse-checkout</c> choose.</summary>
    internal bool IsSparse { get; set; }

    /// <summary>A merge that git gives up resets the files, and there are local changes that it has to bring back then.</summary>
    internal bool MergeMayLoseChanges { get; set; }

    /// <summary>The files with changes that git does not see, and that it resets when it gives up the merge.</summary>
    internal IReadOnlyList<string> MarkedAtMerge { get; set; } = [];

    /// <summary>What git wrote when it could not replace, delete or filter files of the working tree; null when it could.</summary>
    internal string? NotWritten { get; private set; }

    /// <summary>Which hidden changes are only in objects now, because git reset their files; null when there are none.</summary>
    internal string? NotPutBack { get; private set; }

    /// <summary>The changes that git put aside and did not bring back, or not as they were; null when there are none.</summary>
    internal ChangesPutAside? PutAside { get; private set; }

    /// <exception cref="RepositoryLockedException">Another git process holds a lock of the repository.</exception>
    public Task<GitResult> RunAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken) =>
        RunAsync(arguments, WriteInput.None, cancellationToken);

    /// <summary>Runs a write command on paths, which git reads from its standard input.</summary>
    /// <exception cref="RepositoryLockedException">Another git process holds a lock of the repository.</exception>
    public Task<GitResult> RunOnPathsAsync(IReadOnlyList<string> command, IReadOnlyList<string> paths, CancellationToken cancellationToken) =>
        RunOnPathsAsync(command, paths, WriteInput.None, cancellationToken);

    /// <inheritdoc cref="RunOnPathsAsync(IReadOnlyList{string}, IReadOnlyList{string}, CancellationToken)"/>
    public Task<GitResult> RunOnPathsAsync(IReadOnlyList<string> command, IReadOnlyList<string> paths, WriteInput input, CancellationToken cancellationToken) =>
        RunAsync([.. command, .. WriteCommandPolicy.PathArguments], input with { Paths = paths }, cancellationToken);

    /// <summary>Runs a write command with data on standard input or its own time limit.</summary>
    /// <exception cref="RepositoryLockedException">Another git process holds a lock of the repository.</exception>
    /// <exception cref="DamagedObjectsException">The repository has damaged objects that git takes for stored.</exception>
    /// <exception cref="HeadUnreadableException">git would take the current branch for one without commits.</exception>
    /// <exception cref="IndexDamagedException">The command uses the index, which is damaged.</exception>
    /// <exception cref="RefFileSharedException">git takes the commits of another branch for those of the current one.</exception>
    public async Task<GitResult> RunAsync(IReadOnlyList<string> arguments, WriteInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var request = RequestOf(arguments, input);
        var changesFiles = ChangesFiles(arguments);
        if (changesFiles)
        {
            await TakeWorkingTreeAsync(cancellationToken);
        }

        var movesHead = HeadCommands.Contains(request.Subcommand);
        var dependsOnHead = movesHead || changesFiles || request.Subcommand == "read-tree";
        if (!ChangesOnlyStashList(arguments))
        {
            await _index.WaitAsync(request.Subcommand, cancellationToken);
        }

        if (IndexLock.IsUsedBy(request.Subcommand) && request.Subcommand != "read-tree" && input.IndexFile is null)
        {
            await _repository.Index.EnsureWholeAsync(cancellationToken);
        }

        if (!StoresBesideDamaged)
        {
            await Objects.EnsureNoneDamagedAsync(arguments, cancellationToken);
        }

        var autoStash = await AutoStash.BeforeAsync(this, arguments, cancellationToken);
        var rollback = MergeMayLoseChanges && request.Subcommand == "merge" ? await MergeRollback.PrepareAsync(this, cancellationToken) : null;
        var marked = MarkedAtMerge.Count > 0 && request.Subcommand == "merge" ? await MarkedCopies.MakeAsync(this, MarkedAtMerge, cancellationToken) : null;
        if (dependsOnHead && Head is { } seen)
        {
            seen.EnsureIsStill(await HeadPosition.ReadAsync(this, cancellationToken));
            if (!seen.HasCommit && request.Subcommand != "symbolic-ref" && await UnreadableHead.FindAsync(_repository, cancellationToken) is { } unreadable)
            {
                throw unreadable;
            }

            await SharedRefFiles.EnsureHeadIsOwnAsync(this, seen.Name, cancellationToken);
            Head = movesHead ? null : seen;
        }

        var state = Durability.FlushesStateFiles ? StateFiles.Before(_repository) : null;
        GitResult? result = null;
        var errors = string.Empty;
        try
        {
            result = await StartAsync(request, input, cancellationToken);
            errors = result.StandardError;
        }
        catch (GitCommandFailedException failed)
        {
            errors = failed.StandardError;
            NoteNotWritten(request, failed.StandardError);
            if (RepositoryLockedException.IsLockFailure(failed.StandardError))
            {
                throw new RepositoryLockedException(failed.StandardError.Trim(), failed);
            }

            throw;
        }
        catch (GitTimeoutException stopped) when (changesFiles)
        {
            throw new GitTimeoutException(
                $"{stopped.Message} {HalfDone}",
                stopped);
        }
        finally
        {
            if (state is not null)
            {
                await state.FlushChangedAsync();
            }

            if (!ChangesOnlyStashList(arguments) && !RepositoryLockedException.IsLockFailure(errors))
            {
                _index.NoteOwn(request.Subcommand);
            }

            var aside = await AutoStash.KeepNamedAsync(this, errors) ?? await AutoStash.FindNotAppliedAsync(this, errors);
            if (aside is null && autoStash is not null && result?.ExitCode != 0)
            {
                aside = await autoStash.KeepAsync();
            }

            if (aside is null && rollback is not null)
            {
                aside = await rollback.KeepAsync(result?.ExitCode);
            }

            if (aside is null && autoStash is not null && result is not null)
            {
                aside = await autoStash.FindDamagedAsync(result);
            }

            PutAside ??= aside;
            if (marked is not null)
            {
                NotPutBack = await marked.PutBackAsync(result?.ExitCode);
            }

            if (input.WritesManyObjects)
            {
                Durability.FlushMany(Path.Combine(_repository.CommonDirectory, LooseObjects.DirectoryName));
            }
        }

        NoteNotWritten(request, result.StandardError);

        // A fast-forward and a rebase end with 1 at a held lock, the exit code of a stop with conflicts.
        return result.ExitCode != 0 && RepositoryLockedException.IsLockFailure(result.StandardError)
            ? throw new RepositoryLockedException(
                result.StandardError.Trim(),
                new GitCommandFailedException(request.ToString(), result.ExitCode, result.StandardError))
            : result;
    }

    /// <summary>
    /// Runs a command that only converts contents between the working tree and the repository. It is a write command because
    /// it starts the filters of the repository, but it changes nothing, so several of them can run at once.
    /// </summary>
    /// <exception cref="ArgumentException">Another command.</exception>
    internal Task<GitResult> ConvertAsync(IReadOnlyList<string> arguments, WriteInput input, CancellationToken cancellationToken) =>
        arguments is ["cat-file", "--batch", "--filters"] or ["hash-object", "--stdin", "--path", _]
            ? StartAsync(RequestOf(arguments, input), input, cancellationToken)
            : throw new ArgumentException($"git {arguments[0]} may change the repository.", nameof(arguments));

    /// <summary>Like <see cref="ConvertAsync(IReadOnlyList{string}, WriteInput, CancellationToken)"/>, for contents of any size.</summary>
    /// <param name="arguments">The command.</param>
    /// <param name="read">Reads the converted content to its end.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <exception cref="ArgumentException">Another command.</exception>
    internal Task<GitResult> ConvertAsync(IReadOnlyList<string> arguments, Func<Stream, CancellationToken, Task> read, CancellationToken cancellationToken) =>
        arguments is ["cat-file", "--filters", "--path", _, _]
            ? _runner.RunStreamingAsync(RequestOf(arguments, WriteInput.None), read, cancellationToken)
            : throw new ArgumentException($"git {arguments[0]} may change the repository.", nameof(arguments));

    /// <summary>
    /// Waits for a save that runs, lets no other start until the write ends, and reads the config again: another program may have
    /// changed it during the transfer. A network write calls it before it looks at the files it is going to change; other writes have
    /// it from their start.
    /// </summary>
    /// <exception cref="WritesNotAllowedException">The repository defines programs by now and is not trusted.</exception>
    internal async Task HoldWorkingTreeAsync(CancellationToken cancellationToken)
    {
        await TakeWorkingTreeAsync(cancellationToken);
        await Task.WhenAll(_prepare(this, cancellationToken), BeginAsync(cancellationToken));
    }

    /// <summary>
    /// Lets the next command that depends on HEAD run only while HEAD names what it names now, and waits until no other
    /// program uses the index: what the write looks at must not be half done.
    /// </summary>
    /// <exception cref="BranchChangedException">The other program has checked out another branch.</exception>
    /// <exception cref="HeadMovedException">The other program has moved the branch.</exception>
    /// <exception cref="IndexDamagedException">The index is damaged, and git may not notice it.</exception>
    internal async Task BeginAsync(CancellationToken cancellationToken)
    {
        await WaitUntilIsStillAsync(cancellationToken);

        // The way out of an unreadable HEAD needs no index, and the index cannot be repaired before it.
        if (await _repository.Index.IsDamagedAsync(cancellationToken) && await UnreadableHead.FindAsync(_repository, cancellationToken) is null)
        {
            throw new IndexDamagedException();
        }
    }

    /// <summary>Like <see cref="BeginAsync"/>, for a write that repairs the index.</summary>
    internal async Task WaitUntilIsStillAsync(CancellationToken cancellationToken)
    {
        var head = HeadPosition.ReadAsync(this, cancellationToken);
        var hasWaited = await _index.WaitAsync(cancellationToken);
        var seen = await head;
        if (hasWaited)
        {
            seen.EnsureIsStill(await HeadPosition.ReadAsync(this, cancellationToken));
        }

        Head = seen;
    }

    /// <summary>Waits as a command does that takes the lock of the index.</summary>
    internal Task WaitForOthersAsync(CancellationToken cancellationToken) => _index.WaitAsync(cancellationToken);

    private GitRequest RequestOf(IReadOnlyList<string> arguments, WriteInput input)
    {
        IReadOnlyList<KeyValuePair<string, string>> overrides =
        [
            .. _repository.IsBare ? [GitCommandLine.AnyBareRepository] : Array.Empty<KeyValuePair<string, string>>(),
            .. Durability.SettingsOf(arguments[0], input.WritesManyObjects),
            .. LineEndings.SettingsOf(arguments),
            .. input.ConfigOverrides ?? [],
        ];
        return new GitRequest(_repository.CommandDirectory, arguments)
        {
            Writes = true,
            StandardInput = input.StandardInput,
            StandardInputPaths = input.Paths,
            Timeout = input.Timeout,
            SuccessExitCodes = input.SuccessExitCodes ?? GitRequest.DefaultSuccessExitCodes,
            StandardErrorProgress = input.Progress,
            ConfigOverrides = overrides,
            Unattended = input.Unattended,
            ReflogAction = input.ReflogAction,
            IndexFile = input.IndexFile,
        };
    }

    private Task<GitResult> StartAsync(GitRequest request, WriteInput input, CancellationToken cancellationToken) => input.IgnoresOutput
        ? _runner.RunStreamingAsync(request, (output, token) => output.CopyToAsync(Stream.Null, token), cancellationToken)
        : _runner.RunAsync(request, cancellationToken);

    private Task TakeWorkingTreeAsync(CancellationToken cancellationToken) => WorkingTree?.TakeAsync(cancellationToken) ?? Task.CompletedTask;

    private void NoteNotWritten(GitRequest request, string standardError)
    {
        if (ChangesFiles(request.Arguments) && FilesNotWrittenException.IsReported(standardError))
        {
            NotWritten = standardError.Trim();
        }
    }

    /// <summary>Finds the object that a revision names.</summary>
    /// <returns><see langword="null"/> when there is none.</returns>
    /// <exception cref="GitCommandFailedException">
    /// git could not tell, for example because it could not read a file or ran out of memory. That must not pass for a missing
    /// object: without a HEAD, for example, a write needs fewer checks.
    /// </exception>
    public async Task<string?> ResolveAsync(string revision, CancellationToken cancellationToken)
    {
        var request = new GitRequest(_repository.CommandDirectory, ["rev-parse", "--verify", "--quiet", revision]) { SuccessExitCodes = ResolveExitCodes };
        var result = await _runner.RunAsync(request, cancellationToken);
        if (result.ExitCode == 0)
        {
            return Encoding.ASCII.GetString(result.StandardOutput.Span).Trim();
        }

        // Some versions of git end with 1 also when they cannot read an object, but only then they report an error.
        return result.StandardError.Split('\n').Any(line => line.StartsWith("error: ", StringComparison.Ordinal))
            ? throw new GitCommandFailedException(request.ToString(), result.ExitCode, result.StandardError)
            : null;
    }

    /// <summary>Runs a read command (checked by <see cref="ReadOnlyCommandPolicy"/>) as part of the write, for example to report its result.</summary>
    public Task<GitResult> ReadAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken) =>
        ReadAsync(arguments, GitRequest.DefaultSuccessExitCodes, cancellationToken);

    /// <summary>Runs a read command that reports some answers with exit codes (for example <c>rev-parse --verify --quiet</c>).</summary>
    public Task<GitResult> ReadAsync(IReadOnlyList<string> arguments, IReadOnlySet<int> successExitCodes, CancellationToken cancellationToken) =>
        _runner.RunAsync(new GitRequest(_repository.CommandDirectory, arguments) { SuccessExitCodes = successExitCodes }, cancellationToken);

    /// <summary>Runs a read command with data on standard input.</summary>
    public Task<GitResult> ReadAsync(IReadOnlyList<string> arguments, Stream standardInput, CancellationToken cancellationToken) =>
        _runner.RunAsync(new GitRequest(_repository.CommandDirectory, arguments) { StandardInput = standardInput }, cancellationToken);

    /// <summary>Runs a read command with data on standard input and <c>-c</c> settings of Burl's own.</summary>
    public Task<GitResult> ReadAsync(
        IReadOnlyList<string> arguments,
        Stream standardInput,
        IReadOnlyList<KeyValuePair<string, string>> configOverrides,
        CancellationToken cancellationToken) =>
        _runner.RunAsync(new GitRequest(_repository.CommandDirectory, arguments) { StandardInput = standardInput, ConfigOverrides = configOverrides }, cancellationToken);

    /// <summary>Reads all settings that hold in the repository.</summary>
    internal async Task<IReadOnlyList<ConfigEntry>> ReadConfigAsync(CancellationToken cancellationToken) =>
        ConfigListParser.Parse((await ReadAsync(["config", "--list", "--show-scope", "--show-origin", "-z"], cancellationToken)).StandardOutput.Span);

    /// <summary>Runs a read command with <c>-c</c> settings of Burl's own.</summary>
    public Task<GitResult> ReadAsync(
        IReadOnlyList<string> arguments,
        IReadOnlyList<KeyValuePair<string, string>> configOverrides,
        CancellationToken cancellationToken) =>
        _runner.RunAsync(new GitRequest(_repository.CommandDirectory, arguments) { ConfigOverrides = configOverrides }, cancellationToken);
}

/// <summary>Extra input of a write command.</summary>
/// <param name="StandardInput">Data written to git's standard input.</param>
/// <param name="Timeout">Time limit instead of <see cref="GitOptions.HookTimeout"/>.</param>
/// <param name="SuccessExitCodes">Exit codes the caller handles itself instead of <see cref="GitRequest.DefaultSuccessExitCodes"/>.</param>
/// <param name="Progress">Receives git's standard error line by line while it runs (<see cref="GitRequest.StandardErrorProgress"/>).</param>
/// <param name="ConfigOverrides"><c>-c</c> settings of Burl's own for this command (for example an editor that keeps the message).</param>
/// <param name="Paths">Paths written to git's standard input (<see cref="GitRequest.StandardInputPaths"/>).</param>
/// <param name="Unattended">Nobody is there to answer a prompt (<see cref="GitRequest.Unattended"/>).</param>
/// <param name="WritesManyObjects">The command writes many objects and no ref to them, so they may reach the disk together at its end.</param>
/// <param name="IgnoresOutput">The standard output is dropped, however long it is.</param>
/// <param name="ReflogAction">What the reflog says the command was a part of (<see cref="GitRequest.ReflogAction"/>).</param>
/// <param name="IndexFile">The index that the command uses instead of that of the repository (<see cref="GitRequest.IndexFile"/>).</param>
public sealed record WriteInput(
    Stream? StandardInput,
    TimeSpan? Timeout,
    IReadOnlySet<int>? SuccessExitCodes = null,
    IProgress<string>? Progress = null,
    IReadOnlyList<KeyValuePair<string, string>>? ConfigOverrides = null,
    IReadOnlyList<string>? Paths = null,
    bool Unattended = false,
    bool WritesManyObjects = false,
    bool IgnoresOutput = false,
    string? ReflogAction = null,
    string? IndexFile = null)
{
    public static WriteInput None { get; } = new(null, null);
}
