using System.Collections.Frozen;
using System.Text;
using System.Text.RegularExpressions;
using Burl.Core.Git;
using Burl.Core.Operations;
using Burl.Core.Repositories;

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
    private static readonly FrozenSet<string> Commands = FrozenSet.Create(StringComparer.Ordinal, "merge", "pull", "commit", "rebase");
    private static readonly IReadOnlySet<int> VerifyExitCodes = new HashSet<int> { 0, 1, 128 };
    private static readonly GitVersion FirstWithPullSetting = new(2, 51, 0);
    private readonly WriteSession _session;
    private readonly string? _stash;
    private readonly string? _headOfCommit;

    private AutoStash(WriteSession session, string? stash, string? headOfCommit)
    {
        _session = session;
        _stash = stash;
        _headOfCommit = headOfCommit;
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

    /// <summary>Call it before a command. Changes that an earlier merge left behind go to the list of stashes before another merge.</summary>
    /// <returns><see langword="null"/> for a command that puts nothing aside and brings nothing back.</returns>
    public static async Task<AutoStash?> BeforeAsync(WriteSession session, IReadOnlyList<string> command, CancellationToken cancellationToken)
    {
        if (!Commands.Contains(command[0]) || command is ["rebase", "--quit"])
        {
            return null;
        }

        var stash = await ReadAsync(session, Ref, cancellationToken);
        if (stash is not null && command[0] is "merge" or "pull" && await ReadAsync(session, OperationHead.Merge, cancellationToken) is null)
        {
            await StoreAsync(session, stash, isInRef: true);
            stash = null;
        }

        return new AutoStash(session, stash, stash is not null && command[0] == "commit" ? await HeadAsync(session) : null);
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
            return session.PutAside ?? new ChangesPutAside(stash, IsListed: true);
        }
        catch (Exception exception) when (IsFailureOfGit(exception))
        {
            return new ChangesPutAside(stash, IsListed: false);
        }
    }

    /// <summary>Call it when the command failed or was stopped.</summary>
    /// <returns>Where the changes are now; <see langword="null"/> when git brought them back or an operation in progress still does.</returns>
    public async Task<ChangesPutAside?> KeepAsync()
    {
        var left = await ReadAsync(_session, Ref, CancellationToken.None);
        var isMerging = await ReadAsync(_session, OperationHead.Merge, CancellationToken.None) is not null;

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
            return new ChangesPutAside(stash, IsListed: true);
        }
        catch (Exception exception) when (IsFailureOfGit(exception))
        {
            return new ChangesPutAside(stash, IsListed: false);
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
        if (NotStored().Match(standardError) is not { Success: true } message)
        {
            return null;
        }

        var stash = message.Groups["commit"].Value;
        try
        {
            await StoreAsync(session, stash, isInRef: false);
            return new ChangesPutAside(stash, IsListed: true);
        }
        catch (Exception exception) when (IsFailureOfGit(exception))
        {
            return new ChangesPutAside(stash, IsListed: false);
        }
    }

    /// <summary>Stable in the C locale.</summary>
    [GeneratedRegex(@"^error: cannot store (?<commit>[0-9a-f]{40,64})\r?$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex NotStored();

    private static async Task StoreAsync(WriteSession session, string stash, bool isInRef)
    {
        await session.RunAsync(["stash", "store", "--quiet", "--message", "autostash", stash], CancellationToken.None);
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

    /// <returns>Empty before the first commit.</returns>
    private static async Task<string> HeadAsync(WriteSession session) =>
        Encoding.ASCII.GetString((await session.ReadAsync(["rev-parse", "--verify", "--quiet", "HEAD"], VerifyExitCodes, CancellationToken.None)).StandardOutput.Span).Trim();
}

/// <summary>Changes of the user that git put aside and did not bring back.</summary>
/// <param name="Commit">The stash.</param>
/// <param name="IsListed">It is in the list of stashes; otherwise git could not add it there.</param>
internal sealed record ChangesPutAside(string Commit, bool IsListed);
