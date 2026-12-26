using System.Collections.Frozen;
using System.Diagnostics;
using System.Text;
using Burl.Core.Git;
using Burl.Core.Parsing;
using Burl.Core.Repositories;
using Burl.Core.Storage;

namespace Burl.Core.Writing;

/// <summary>
/// One write operation in progress: runs write commands in the repository with the runner that applies no read
/// overrides, waits a moment for another process that holds the index, and reports git's lock files as
/// <see cref="RepositoryLockedException"/>.
/// </summary>
public sealed class WriteSession(RepositoryContext repository, IGitRunner runner, IFreeSpace? freeSpace, TimeSpan indexLockWait)
{
    private static readonly IReadOnlySet<int> ResolveExitCodes = new HashSet<int> { 0, 1 };

    /// <summary>The commands that write files of the working tree, and leave some of them written when they are stopped.</summary>
    private static readonly FrozenSet<string> FileCommands = FrozenSet.Create(
        StringComparer.Ordinal, "checkout", "cherry-pick", "merge", "rebase", "reset", "restore", "revert", "stash", "switch");

    /// <summary>The commands that move HEAD or the branch it is on.</summary>
    private static readonly FrozenSet<string> HeadCommands = FrozenSet.Create(
        StringComparer.Ordinal, "checkout", "cherry-pick", "commit", "merge", "rebase", "reset", "revert", "switch");

    /// <summary>What to do after a command that was stopped while it changed files.</summary>
    internal const string HalfDone = "Some files may have their new content already and look like changes of yours: discard the changes you did not make, then try again.";

    /// <param name="command">A git command line, as a <see cref="GitCommandFailedException"/> names it.</param>
    internal static bool ChangesFiles(string command) => command.Split(' ') is ["git", _, ..] words && ChangesFiles(words[1..]);

    private static bool ChangesFiles(IReadOnlyList<string> arguments) => FileCommands.Contains(arguments[0]) && arguments is not ["stash", "create" or "drop" or "store", ..];

    /// <summary>The list of stashes depends neither on the index nor on HEAD, and the place of a stash in it changes with time.</summary>
    private static bool ChangesOnlyStashList(IReadOnlyList<string> arguments) => arguments is ["stash", "drop" or "store", ..];

    /// <summary>What HEAD named before the write looked at anything; null when it does not matter.</summary>
    private HeadPosition? _head;

    /// <summary>When another process had released the index that a command waited for.</summary>
    private long? _indexReleasedAt;

    public RepositoryContext Repository => repository;

    /// <summary>The turn to change files; null for a write that changes none.</summary>
    internal WorkingTreeHold? WorkingTree { get; init; }

    /// <summary>How the commands make sure that what they wrote is on the disk.</summary>
    internal Durability Durability { get; set; } = Durability.AsConfigured;

    /// <summary>What the write puts on the disk.</summary>
    internal DiskSpace Space { get; } = new(repository, freeSpace);

    /// <summary>The filters that must work before a command changes files.</summary>
    internal RequiredFilters RequiredFilters { get; set; } = RequiredFilters.None;

    /// <summary>The working tree has only the files that the rules of <c>git sparse-checkout</c> choose.</summary>
    internal bool IsSparse { get; set; }

    /// <summary>A merge that git gives up resets the files, and there are local changes that it has to bring back then.</summary>
    internal bool MergeMayLoseChanges { get; set; }

    /// <summary>What git wrote when it could not replace, delete or filter files of the working tree; null when it could.</summary>
    internal string? NotWritten { get; private set; }

    /// <summary>The changes that git put aside and did not bring back; null when there are none.</summary>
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
    public async Task<GitResult> RunAsync(IReadOnlyList<string> arguments, WriteInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        IReadOnlyList<KeyValuePair<string, string>> overrides =
        [
            .. repository.IsBare ? [GitCommandLine.AnyBareRepository] : Array.Empty<KeyValuePair<string, string>>(),
            .. input.WritesManyObjects ? Durability.SettingsForMany : Durability.Settings,
            .. input.ConfigOverrides ?? [],
        ];
        var request = new GitRequest(repository.CommandDirectory, arguments)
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
        };
        var changesFiles = ChangesFiles(arguments);
        if (changesFiles)
        {
            await TakeWorkingTreeAsync(cancellationToken);
        }

        var movesHead = HeadCommands.Contains(request.Subcommand);
        var dependsOnHead = movesHead || changesFiles;
        if (!ChangesOnlyStashList(arguments))
        {
            await WaitForIndexAsync(request.Subcommand, dependsOnHead, cancellationToken);
        }

        var autoStash = await AutoStash.BeforeAsync(this, arguments, cancellationToken);
        var rollback = MergeMayLoseChanges && request.Subcommand == "merge" ? await MergeRollback.PrepareAsync(this, cancellationToken) : null;
        if (dependsOnHead && _head is { } seen)
        {
            seen.EnsureIsStill(await HeadPosition.ReadAsync(this, cancellationToken));
            _head = movesHead ? null : seen;
        }

        GitResult? result = null;
        var errors = string.Empty;
        try
        {
            result = input.IgnoresOutput
                ? await runner.RunStreamingAsync(request, (output, token) => output.CopyToAsync(Stream.Null, token), cancellationToken)
                : await runner.RunAsync(request, cancellationToken);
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
            var aside = await AutoStash.KeepNamedAsync(this, errors);
            if (aside is null && autoStash is not null && result?.ExitCode != 0)
            {
                aside = await autoStash.KeepAsync();
            }

            if (aside is null && rollback is not null)
            {
                aside = await rollback.KeepAsync(result?.ExitCode);
            }

            PutAside ??= aside;

            if (input.WritesManyObjects)
            {
                Durability.FlushMany(repository.CommonDirectory);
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
    /// Waits for a save that runs and lets no other start until the write ends. A network write calls it before it looks
    /// at the files it is going to change; other writes have it from their start.
    /// </summary>
    internal async Task HoldWorkingTreeAsync(CancellationToken cancellationToken)
    {
        await TakeWorkingTreeAsync(cancellationToken);
        await NoteHeadAsync(cancellationToken);
    }

    /// <summary>Lets the next command that depends on HEAD run only while HEAD names what it names now.</summary>
    internal async Task NoteHeadAsync(CancellationToken cancellationToken) => _head = await HeadPosition.ReadAsync(this, cancellationToken);

    /// <summary>Waits as a command that depends on HEAD does: a program that changes files may add a stash when it has released the index.</summary>
    internal Task WaitForOthersAsync(CancellationToken cancellationToken) => WaitForIndexAsync("stash", dependsOnHead: true, cancellationToken);

    private Task TakeWorkingTreeAsync(CancellationToken cancellationToken) => WorkingTree?.TakeAsync(cancellationToken) ?? Task.CompletedTask;

    /// <summary>Waits for a process that holds the index, and before a command that depends on HEAD also until that process has moved it.</summary>
    private async Task WaitForIndexAsync(string command, bool dependsOnHead, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        do
        {
            if (await IndexLock.WaitAsync(repository.GitDirectory, command, indexLockWait, cancellationToken))
            {
                _indexReleasedAt = Stopwatch.GetTimestamp();
            }

            var rest = dependsOnHead && _indexReleasedAt is { } released ? IndexLock.TimeToMoveHead - Stopwatch.GetElapsedTime(released) : TimeSpan.Zero;
            if (rest <= TimeSpan.Zero)
            {
                return;
            }

            await Task.Delay(rest, cancellationToken);
        }
        while (Stopwatch.GetElapsedTime(started) < indexLockWait);
    }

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
        var request = new GitRequest(repository.CommandDirectory, ["rev-parse", "--verify", "--quiet", revision]) { SuccessExitCodes = ResolveExitCodes };
        var result = await runner.RunAsync(request, cancellationToken);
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
        runner.RunAsync(new GitRequest(repository.CommandDirectory, arguments) { SuccessExitCodes = successExitCodes }, cancellationToken);

    /// <summary>Runs a read command with data on standard input.</summary>
    public Task<GitResult> ReadAsync(IReadOnlyList<string> arguments, Stream standardInput, CancellationToken cancellationToken) =>
        runner.RunAsync(new GitRequest(repository.CommandDirectory, arguments) { StandardInput = standardInput }, cancellationToken);

    /// <summary>Runs a read command with data on standard input and <c>-c</c> settings of Burl's own.</summary>
    public Task<GitResult> ReadAsync(
        IReadOnlyList<string> arguments,
        Stream standardInput,
        IReadOnlyList<KeyValuePair<string, string>> configOverrides,
        CancellationToken cancellationToken) =>
        runner.RunAsync(new GitRequest(repository.CommandDirectory, arguments) { StandardInput = standardInput, ConfigOverrides = configOverrides }, cancellationToken);

    /// <summary>Reads all settings that hold in the repository.</summary>
    internal async Task<IReadOnlyList<ConfigEntry>> ReadConfigAsync(CancellationToken cancellationToken) =>
        ConfigListParser.Parse((await ReadAsync(["config", "--list", "--show-scope", "--show-origin", "-z"], cancellationToken)).StandardOutput.Span);

    /// <summary>Runs a read command with <c>-c</c> settings of Burl's own.</summary>
    public Task<GitResult> ReadAsync(
        IReadOnlyList<string> arguments,
        IReadOnlyList<KeyValuePair<string, string>> configOverrides,
        CancellationToken cancellationToken) =>
        runner.RunAsync(new GitRequest(repository.CommandDirectory, arguments) { ConfigOverrides = configOverrides }, cancellationToken);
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
    string? ReflogAction = null)
{
    public static WriteInput None { get; } = new(null, null);
}
