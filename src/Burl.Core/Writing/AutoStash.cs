using System.Collections.Frozen;
using System.Text;
using System.Text.RegularExpressions;
using Burl.Core.Git;
using Burl.Core.Operations;
using Burl.Core.Repositories;
using Burl.Core.Stashes;

namespace Burl.Core.Writing;

/// <summary>
/// Keeps hold of the changes that <c>merge.autoStash</c> and <c>rebase.autoStash</c> put aside. Until the operation ends
/// only the ref <c>MERGE_AUTOSTASH</c> or a file of the rebase names them, which no list shows. git leaves them there when
/// it stops before the operation is in progress, or before it applied them after the commit of a merge, and deletes the
/// ref before it finds out that it cannot abort the merge. The changes are in no file and in no stash then.
/// </summary>
internal sealed partial class AutoStash
{
    private const string Ref = OperationHead.MergeAutoStash;
    private static readonly FrozenSet<string> Commands = FrozenSet.Create(StringComparer.Ordinal, "merge", "commit", "rebase");

    /// <summary>
    /// A merge overwrites the ref of an earlier one (newer git refuses to start), and the others apply its changes in the
    /// middle of their commits. A commit is not one of them: it ends a merge, also one with <c>--squash</c>, and then brings
    /// the changes back.
    /// </summary>
    private static readonly FrozenSet<string> StartedOnlyWithoutLeftovers = FrozenSet.Create(StringComparer.Ordinal, "merge", "rebase", "cherry-pick", "revert");

    private static readonly IReadOnlySet<int> VerifyExitCodes = new HashSet<int> { 0, 1, 128 };
    private static readonly GitVersion FirstWithPullSetting = new(2, 51, 0);
    private readonly WriteSession _session;
    private readonly string? _stash;
    private readonly string? _headOfCommit;
    private readonly string? _stashOfRebase;

    private AutoStash(WriteSession session, string? stash, string? headOfCommit, string? stashOfRebase)
    {
        _session = session;
        _stash = stash;
        _headOfCommit = headOfCommit;
        _stashOfRebase = stashOfRebase;
    }

    /// <summary>Whether the user's settings let git put local changes aside before a merge or rebase.</summary>
    /// <param name="session">The write.</param>
    /// <param name="command"><c>merge</c> or <c>rebase</c>.</param>
    /// <param name="isPull">It is a part of a pull, which has a setting of its own.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    public static async Task<bool> IsSetAsync(WriteSession session, string command, bool isPull, CancellationToken cancellationToken)
    {
        var entries = await session.ReadConfigAsync(cancellationToken);
        return isPull && entries.Any(entry => entry.Key == "pull.autostash") && await HasPullSettingAsync(session, cancellationToken)
            ? RepositoryConfig.IsSet(entries, "pull.autostash")
            : RepositoryConfig.IsSet(entries, command + ".autostash");
    }

    /// <summary>
    /// The changes that a merge left behind: it is not in progress, so git brings them back only after the next commit. The
    /// ref does not keep them from <c>git gc</c>, which deletes them after two weeks (<c>gc.pruneExpire</c>).
    /// </summary>
    /// <returns><see langword="null"/> when there are none, or no longer.</returns>
    /// <exception cref="GitCommandFailedException">git could not tell whether they are still there.</exception>
    public static async Task<string?> LeftBehindAsync(WriteSession session, CancellationToken cancellationToken) =>
        await NamedLeftBehindAsync(session.Repository, cancellationToken) is { } stash
            ? await session.ResolveAsync(stash + "^{commit}", cancellationToken)
            : null;

    /// <summary>The same for the status, which also has to work when git cannot read the changes.</summary>
    /// <returns><see langword="null"/> when there are none, or git finds none.</returns>
    public static async Task<string?> ReadLeftBehindAsync(RepositoryContext repository, CancellationToken cancellationToken) =>
        await NamedLeftBehindAsync(repository, cancellationToken) is { } stash
        && await repository.Objects.GetInfoAsync(stash, cancellationToken) is not null
            ? stash
            : null;

    private static async Task<string?> NamedLeftBehindAsync(RepositoryContext repository, CancellationToken cancellationToken) =>
        await OperationHead.ReadAsync(repository, Ref, cancellationToken) is { } stash
        && !await OperationHead.IsMergingAsync(repository, cancellationToken)
            ? stash
            : null;

    /// <summary>Moves the changes that a merge left behind to the list of stashes.</summary>
    public static Task KeepLeftBehindAsync(WriteSession session, string stash) => StoreAsync(session, stash, isInRef: true);

    /// <summary>Call it before a command. Changes that an earlier merge left behind go to the list of stashes before another operation.</summary>
    /// <returns><see langword="null"/> for a command that puts nothing aside and brings nothing back.</returns>
    public static async Task<AutoStash?> BeforeAsync(WriteSession session, IReadOnlyList<string> command, CancellationToken cancellationToken)
    {
        if (command is ["rebase", "--quit"])
        {
            return null;
        }

        if (StartedOnlyWithoutLeftovers.Contains(command[0]) && await LeftBehindAsync(session, cancellationToken) is { } left)
        {
            await KeepLeftBehindAsync(session, left);
        }

        if (!Commands.Contains(command[0]))
        {
            return null;
        }

        var stash = await ReadAsync(session, Ref, cancellationToken);
        return new AutoStash(
            session,
            stash,
            stash is not null && command[0] == "commit" ? await HeadAsync(session) : null,
            command[0] == "rebase" ? await OperationDetails.AutoStashAsync(session, OperationInProgress.Rebase, cancellationToken) : null);
    }

    /// <summary>Ends a rebase that git did not start after it had put the changes aside. It cannot be continued or aborted.</summary>
    /// <returns><see langword="null"/> when there is no such rebase.</returns>
    public static async Task<ChangesPutAside?> EndUnstartedRebaseAsync(WriteSession session)
    {
        if (await OperationDetails.StashOfUnstartedRebaseAsync(session.Repository, CancellationToken.None) is not { } stash)
        {
            return null;
        }

        try
        {
            await session.RunAsync(["rebase", "--quit"], CancellationToken.None);
            return session.PutAside ?? new ChangesPutAside(stash, StashPlace.List);
        }
        catch (Exception exception) when (IsFailureOfGit(exception))
        {
            return await NotStoredAsync(session, stash);
        }
    }

    /// <summary>Call it when the command failed or was stopped.</summary>
    /// <returns>Where the changes are now; <see langword="null"/> when git brought them back or an operation in progress still does.</returns>
    public async Task<ChangesPutAside?> KeepAsync()
    {
        var left = await ReadAsync(_session, Ref, CancellationToken.None);
        var isMerging = await OperationHead.IsMergingAsync(_session.Repository, CancellationToken.None);

        // A commit deletes the ref only after it applied the changes, and leaves it alone when it is not made.
        var isCommit = _headOfCommit is not null;
        if ((isCommit ? left : left ?? _stash) is not { } stash
            || (isMerging && left is not null)
            || (isCommit && await HeadAsync(_session) == _headOfCommit))
        {
            return await EndUnstartedRebaseAsync(_session);
        }

        try
        {
            if (isMerging)
            {
                await _session.RunAsync(["update-ref", Ref, stash], CancellationToken.None);
                return null;
            }

            await StoreAsync(_session, stash, isInRef: left is not null);
            return new ChangesPutAside(stash, StashPlace.List);
        }
        catch (Exception exception) when (IsFailureOfGit(exception))
        {
            return await NotStoredAsync(_session, stash);
        }
    }

    /// <summary>
    /// Compares the changes that git brought back with those that it had put aside. Burl looks for binary files that git would
    /// damage before the write, but not all attributes are known then: those of the last commit may come from a merge.
    /// git also leaves out what was only staged. Burl does not start an operation then, but another program may have done so.
    /// </summary>
    /// <param name="result">What the command said.</param>
    /// <returns><see langword="null"/> when nothing came back, or all of it as it was. Otherwise, also when that is not certain, the changes are in a stash too.</returns>
    public async Task<ChangesPutAside?> FindDamagedAsync(GitResult result)
    {
        if (!Applied().IsMatch(result.StandardError))
        {
            return null;
        }

        var named = Created().Match(Encoding.UTF8.GetString(result.StandardOutput.Span)) is { Success: true } created ? created.Groups["commit"].Value : _stashOfRebase ?? _stash;
        if (named is null)
        {
            return null;
        }

        var stash = named;
        try
        {
            stash = await _session.ResolveAsync(named + "^{commit}", CancellationToken.None) ?? named;
            var changes = await TreeChanges.BetweenAsync(_session, stash + "^1", stash, CancellationToken.None);
            var onlyStaged = await StashList.FindOnlyStagedAsync(_session, stash, changes, CancellationToken.None);
            var compared = await BinaryAsText.CompareAsync(_session, stash + "^1", changes.Contents, CancellationToken.None);
            return compared switch
            {
                { Converted.Count: > 0 } => await AddToListAsync(_session, stash) with { Damaged = compared.Converted },
                { Absent.Count: > 0 } => await AddToListAsync(_session, stash) with
                {
                    Unknown = $"{FilesInTheWayException.Name(compared.Absent)} {(compared.Absent.Count == 1 ? "is" : "are")} not in the folder",
                    OnlyStaged = onlyStaged,
                },
                _ when onlyStaged.Count > 0 => await AddToListAsync(_session, stash) with { OnlyStaged = onlyStaged },
                _ => null,
            };
        }
        catch (Exception exception) when (IsFailureOfGit(exception) || exception is IOException or UnauthorizedAccessException)
        {
            // The write is done, so this must not look like its failure.
            return await AddToListAsync(_session, stash) with { Unknown = exception.Message };
        }
    }

    /// <summary>
    /// Adds changes to the list of stashes that git could neither bring back nor add there. git names them only in a message
    /// then, and often ends with success. A command that ends a merge that never got its commit, like a switch, adds them too.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="standardError">What git wrote.</param>
    /// <returns><see langword="null"/> when there are none.</returns>
    public static async Task<ChangesPutAside?> KeepNamedAsync(WriteSession session, string standardError)
    {
        return NotStored().Match(standardError) is { Success: true } message
            ? await AddToListAsync(session, message.Groups["commit"].Value)
            : null;
    }

    /// <summary>
    /// Finds the changes that git could not bring back at the end of an operation, for example because a hook changed the
    /// same file. git adds them to the list of stashes, and the operation still ends with success.
    /// </summary>
    /// <param name="session">The write.</param>
    /// <param name="standardError">What git wrote.</param>
    /// <returns><see langword="null"/> when there are none, and when they are back with conflicts, which the status shows.</returns>
    public static async Task<ChangesPutAside?> FindNotAppliedAsync(WriteSession session, string standardError) =>
        NotApplied().IsMatch(standardError)
        && await session.ResolveAsync(StashList.Ref, CancellationToken.None) is { } stash
        && await ConflictedPath.ReadAllAsync(session, CancellationToken.None) is { Count: 0 }
            ? new ChangesPutAside(stash, StashPlace.List)
            : null;

    /// <summary>Adds changes that no file has any more to the list of stashes.</summary>
    /// <returns>Where they are now.</returns>
    public static async Task<ChangesPutAside> AddToListAsync(WriteSession session, string stash)
    {
        try
        {
            await StoreAsync(session, stash, isInRef: false);
            return new ChangesPutAside(stash, StashPlace.List);
        }
        catch (Exception exception) when (IsFailureOfGit(exception))
        {
            return await NotStoredAsync(session, stash);
        }
    }

    /// <summary>Stable in the C locale. The progress of a rebase ends with a carriage return only, so the message can follow it in one line.</summary>
    [GeneratedRegex(@"(?:^|\r)error: cannot store (?<commit>[0-9a-f]{40,64})\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex NotStored();

    /// <summary>Stable in the C locale. An older git says the same of conflicts.</summary>
    [GeneratedRegex(@"(?:^|\r)(?:error: could not apply autostash; your changes are safe in the stash|Applying autostash resulted in conflicts\.)\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex NotApplied();

    /// <summary>What git says on its standard output when it puts changes aside (stable in the C locale).</summary>
    [GeneratedRegex(@"^Created autostash: (?<commit>[0-9a-f]{4,64})\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Created();

    /// <summary>What git says on its standard error when it has brought them back (stable in the C locale).</summary>
    [GeneratedRegex(@"(?:^|\r)Applied autostash\.\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Applied();

    private static async Task<ChangesPutAside> NotStoredAsync(WriteSession session, string stash)
    {
        try
        {
            return new ChangesPutAside(stash, await session.ResolveAsync(stash + "^{commit}", CancellationToken.None) is null ? StashPlace.Deleted : StashPlace.Commit);
        }
        catch (Exception exception) when (IsFailureOfGit(exception))
        {
            return new ChangesPutAside(stash, StashPlace.Commit);
        }
    }

    private static async Task StoreAsync(WriteSession session, string stash, bool isInRef)
    {
        await StashList.StoreAsync(session, stash, "autostash");
        if (isInRef)
        {
            await session.RunAsync(["update-ref", "-d", Ref, stash], CancellationToken.None);
        }
    }

    private static async Task<bool> HasPullSettingAsync(WriteSession session, CancellationToken cancellationToken) =>
        !GitVersion.TryParse(Encoding.UTF8.GetString((await session.ReadAsync(["version"], cancellationToken)).StandardOutput.Span), out var version)
        || version >= FirstWithPullSetting;

    private static bool IsFailureOfGit(Exception exception) =>
        exception is GitCommandFailedException or RepositoryLockedException or GitTimeoutException;

    private static Task<string?> ReadAsync(WriteSession session, string name, CancellationToken cancellationToken) =>
        OperationHead.ReadAsync(session.Repository, name, cancellationToken);

    /// <returns>Empty before the first commit, and when git cannot tell: the changes then go to the list of stashes.</returns>
    private static async Task<string> HeadAsync(WriteSession session) =>
        Encoding.ASCII.GetString((await session.ReadAsync(["rev-parse", "--verify", "--quiet", "HEAD"], VerifyExitCodes, CancellationToken.None)).StandardOutput.Span).Trim();
}

/// <summary>Changes of the user that git put aside and did not bring back, or not as they were.</summary>
/// <param name="Commit">The stash.</param>
/// <param name="Place">Where the stash is.</param>
internal sealed record ChangesPutAside(string Commit, StashPlace Place)
{
    /// <summary>The binary files that git brought back with other bytes; empty when it brought back nothing.</summary>
    public IReadOnlyList<string> Damaged { get; init; } = [];

    /// <summary>Why Burl cannot tell whether git brought all of them back as they were; null when it can.</summary>
    public string? Unknown { get; init; }

    /// <summary>The files that git brought back without their staged content, which was another one.</summary>
    public IReadOnlyList<string> OnlyStaged { get; init; } = [];

    /// <param name="repository">The repository.</param>
    /// <param name="inner">Why git stopped; null when it did not.</param>
    public Exception ToException(RepositoryContext repository, Exception? inner) =>
        Damaged.Count > 0 ? BinaryAsTextException.BroughtBack(Damaged, Commit, Place, repository, inner)
        : Unknown is not null ? ChangesPutAsideException.NotCompared(Commit, Place, Unknown, OnlyStaged, inner)
        : OnlyStaged.Count > 0 ? ChangesPutAsideException.WithoutStaged(Commit, Place, OnlyStaged, inner)
        : new ChangesPutAsideException(Commit, Place, inner);
}
