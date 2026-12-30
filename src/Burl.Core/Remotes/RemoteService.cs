using System.Runtime.ExceptionServices;
using System.Text;
using Burl.Core.Branches;
using Burl.Core.Git;
using Burl.Core.Operations;
using Burl.Core.Parsing;
using Burl.Core.Repositories;
using Burl.Core.Staging;
using Burl.Core.Writing;

namespace Burl.Core.Remotes;

/// <summary>A configured remote. An HTTP(S) URL is shown without the user name or token it may contain.</summary>
public sealed record RemoteInfo(string Name, string Url);

/// <summary>How a pull combines the upstream's commits with the local branch.</summary>
public enum PullMode
{
    /// <summary>As the user's <c>pull.rebase</c>, <c>pull.ff</c> or <c>branch.&lt;name&gt;.rebase</c> say; without them only fast-forward.</summary>
    Default,

    /// <summary>Merge the upstream into the local branch.</summary>
    Merge,

    /// <summary>Rebase the local commits onto the upstream.</summary>
    Rebase,
}

/// <summary>A finished pull.</summary>
/// <param name="StoppedIn">The merge or rebase that stopped with conflicts, or null when the pull completed.</param>
public sealed record PullResult(OperationInProgress? StoppedIn);

/// <summary>A finished push.</summary>
/// <param name="Remote">The remote pushed to.</param>
/// <param name="Branch">The local branch pushed.</param>
/// <param name="UpToDate">The remote branch already had the local branch's commit.</param>
public sealed record PushResult(string Remote, string Branch, bool UpToDate);

/// <summary>Fetches from remotes, pulls into and pushes the current branch, with git's progress reported line by line.</summary>
public static class RemoteService
{
    private static readonly IReadOnlySet<int> ConfigExitCodes = new HashSet<int> { 0, 1 };
    private static readonly IReadOnlySet<int> ForkPointExitCodes = new HashSet<int> { 0, 1, 128 };
    private const long MaxFetchHeadBytes = 64 * 1024 * 1024;

    /// <summary>Variables with an ssh program of the user's.</summary>
    private static readonly IReadOnlyList<string> SshVariables = ["GIT_SSH_COMMAND", "GIT_SSH"];

    /// <summary>git's default ssh, told not to ask for a passphrase or a host key on the terminal Burl was started from.</summary>
    private static readonly IReadOnlyList<KeyValuePair<string, string>> BatchSsh = [new("core.sshCommand", "ssh -o BatchMode=yes")];

    /// <summary>The configured remotes in the order git lists them.</summary>
    public static async Task<IReadOnlyList<RemoteInfo>> ListAsync(IGitRunner runner, string repositoryPath, CancellationToken cancellationToken)
    {
        var entries = await RepositoryConfig.ReadAsync(runner, repositoryPath, cancellationToken);
        return Remotes(entries);
    }

    /// <summary>Fetches one remote, or all of them, as configured (refspecs, <c>fetch.prune</c>, tags).</summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">The repository.</param>
    /// <param name="remote">A configured remote, or null for all of them.</param>
    /// <param name="progress">Receives git's progress lines.</param>
    /// <param name="timeout">Time limit of the transfer.</param>
    /// <param name="cancellationToken">Cancels the fetch.</param>
    /// <exception cref="ArgumentException">The remote is not configured.</exception>
    /// <exception cref="FetchOverwritesBranchesException">The configuration lets the fetch replace or delete local branches.</exception>
    /// <exception cref="RemoteNamesCollideException">The remote has names that this disk does not tell apart.</exception>
    /// <exception cref="RemoteAuthenticationFailedException">The remote refused or needed credentials.</exception>
    /// <exception cref="GitRefusedException">git failed and said why (for example an unreachable host).</exception>
    public static Task FetchAsync(
        RepositoryWriter writer,
        RepositoryContext repository,
        string? remote,
        IProgress<string>? progress,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        return writer.RunNetworkAsync(repository, async (session, token) =>
        {
            string[] command = ["fetch", "--progress", "--no-recurse-submodules", "--all"];
            if (remote is not null)
            {
                await EnsureRemoteAsync(session, remote, token);
                command = ["fetch", "--progress", "--no-recurse-submodules", remote];
            }

            var config = await session.ReadConfigAsync(token);
            EnsureKeepsBranches(repository, config, remote is null ? FetchedByAll(config) : [remote]);
            await FetchAsync(session, command, new WriteInput(null, timeout, Progress: progress), isPull: false, token);
        }, cancellationToken);
    }

    /// <summary>
    /// Fetches all remotes while nobody waits for it: it asks for no credentials and gives way to the user's own fetch,
    /// pull and push (<see cref="RepositoryWriter.RunInBackgroundAsync"/>). It writes only branches of remotes and new
    /// tags, whatever else the remotes are configured to write or prune.
    /// </summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">The repository.</param>
    /// <param name="timeout">Time limit of the transfer.</param>
    /// <param name="cancellationToken">Cancels the fetch.</param>
    /// <returns>Whether it ran to its end; false when it gave way.</returns>
    /// <exception cref="RemoteAuthenticationFailedException">A remote refused or needed credentials.</exception>
    /// <exception cref="GitRefusedException">git failed and said why (for example an unreachable host).</exception>
    public static Task<bool> FetchInBackgroundAsync(RepositoryWriter writer, RepositoryContext repository, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        return writer.RunInBackgroundAsync(repository, async (session, token) =>
        {
            var configured = await session.ReadAsync(["config", "--get", "core.sshCommand"], ConfigExitCodes, token);
            var hasSshCommand = configured.ExitCode == 0 || SshVariables.Any(name => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name)));
            var input = new WriteInput(null, timeout, ConfigOverrides: hasSshCommand ? null : BatchSsh, Unattended: true);
            string[] command = ["fetch", "--quiet", "--no-recurse-submodules", "--no-write-fetch-head", "--no-prune-tags"];
            var config = await session.ReadConfigAsync(token);
            var remotes = FetchedByAll(config);
            if (repository.Capabilities.FetchAllKeepsFetchHead && !remotes.Any(remote => FetchTargets.Of(config, remote).WritesElsewhere))
            {
                await NetworkAsync(session, [.. command, "--all"], input, token);
            }
            else
            {
                await FetchEachAsync(session, config, remotes, command, input, token);
            }
        }, cancellationToken);
    }

    /// <summary>Fetches one remote after another, also after one that failed. One that writes more than its branches gets only the refspecs of these.</summary>
    private static async Task FetchEachAsync(
        WriteSession session,
        IReadOnlyList<ConfigEntry> config,
        IReadOnlyList<string> remotes,
        string[] command,
        WriteInput input,
        CancellationToken cancellationToken)
    {
        Exception? failure = null;
        foreach (var remote in remotes)
        {
            var targets = FetchTargets.Of(config, remote);
            try
            {
                if (!targets.WritesElsewhere)
                {
                    await NetworkAsync(session, [.. command, remote], input, cancellationToken);
                }
                else if (targets.Tracking.Count > 0)
                {
                    using var refspecs = new MemoryStream(Encoding.UTF8.GetBytes(string.Join('\n', targets.Tracking) + "\n"));
                    await NetworkAsync(session, [.. command, "--refmap=", "--stdin", remote], input with { StandardInput = refspecs }, cancellationToken);
                }
            }
            catch (Exception exception) when (exception is GitRefusedException or RemoteAuthenticationFailedException)
            {
                failure ??= exception;
            }
        }

        if (failure is not null)
        {
            ExceptionDispatchInfo.Throw(failure);
        }
    }

    /// <summary>The remotes that <c>fetch --all</c> does not skip.</summary>
    private static IReadOnlyList<string> FetchedByAll(IReadOnlyList<ConfigEntry> config) =>
        [.. Remotes(config).Select(remote => remote.Name).Where(remote => !IsSkippedByFetchAll(config, remote))];

    /// <summary>A bare repository without worktrees may mirror another one: its branches are copies then.</summary>
    /// <exception cref="FetchOverwritesBranchesException">A remote may replace or delete local branches.</exception>
    private static void EnsureKeepsBranches(RepositoryContext repository, IReadOnlyList<ConfigEntry> config, IReadOnlyList<string> remotes)
    {
        if (repository.IsBare && !Directory.Exists(Path.Combine(repository.CommonDirectory, "worktrees")))
        {
            return;
        }

        foreach (var remote in remotes)
        {
            if (FetchTargets.Of(config, remote).Overwriting is { } refspec)
            {
                throw new FetchOverwritesBranchesException(remote, refspec);
            }
        }
    }

    /// <summary>The last of <c>remote.&lt;name&gt;.skipFetchAll</c> and its older name <c>skipDefaultUpdate</c> wins.</summary>
    private static bool IsSkippedByFetchAll(IReadOnlyList<ConfigEntry> entries, string remote) =>
        entries.LastOrDefault(entry => entry.Key == $"remote.{remote}.skipfetchall" || entry.Key == $"remote.{remote}.skipdefaultupdate") is { } skip
        && RepositoryConfig.IsTrue(skip.Value);

    /// <summary>
    /// Pulls the upstream of the current branch into it: fetches, checks whether the new commits have files that git would
    /// overwrite without a word, and then merges or rebases exactly these commits, like <c>git pull</c> would.
    /// </summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">A repository with a working tree.</param>
    /// <param name="branch">The branch the user saw as the current one; null for whichever is.</param>
    /// <param name="mode">How to combine the commits.</param>
    /// <param name="progress">Receives git's progress lines.</param>
    /// <param name="timeout">Time limit of the transfer and the merge or rebase, hooks included.</param>
    /// <param name="cancellationToken">Cancels the pull until it changes files.</param>
    /// <exception cref="NoCurrentBranchException">HEAD is not on a branch with commits.</exception>
    /// <exception cref="BranchChangedException">Another branch than the given one is checked out.</exception>
    /// <exception cref="UpstreamMissingException">The branch has no upstream.</exception>
    /// <exception cref="PullNotFastForwardException">Only fast-forwarding was allowed and the branches have diverged.</exception>
    /// <exception cref="FetchOverwritesBranchesException">The configuration lets the fetch replace or delete local branches.</exception>
    /// <exception cref="RefFileSharedException">git takes another branch for the current one, whose name differs only in letter case.</exception>
    /// <exception cref="RemoteNamesCollideException">The remote has names that this disk does not tell apart.</exception>
    /// <exception cref="RemoteAuthenticationFailedException">The remote refused or needed credentials.</exception>
    /// <exception cref="EarlierCommitsMissingException">git needs commits that a shallow clone does not have.</exception>
    /// <exception cref="FilesInTheWayException">git would overwrite files that it does not track.</exception>
    /// <exception cref="MarkedFilesChangedException">git could throw away changes of files it was told to take for unchanged.</exception>
    /// <exception cref="LocalChangesInTheWayException">git would refuse the merge because of local changes.</exception>
    /// <exception cref="FilesHeldException">git could not replace or delete some of the files.</exception>
    /// <exception cref="OperationInProgressException">A merge or cherry-pick waits for its commit.</exception>
    /// <exception cref="GitRefusedException">git refused, for example because local changes would be overwritten.</exception>
    /// <exception cref="OperationStoppedException">The merge or rebase stopped, but not at a conflict.</exception>
    public static Task<PullResult> PullAsync(
        RepositoryWriter writer,
        RepositoryContext repository,
        string? branch,
        PullMode mode,
        IPullProgress? progress,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        StagingService.EnsureWorkingTree(repository);
        return writer.RunNetworkAsync(repository, async (session, token) =>
        {
            var head = await RequireHeadAsync(session, branch, token);
            if (head.UpstreamRemote is null)
            {
                throw new UpstreamMissingException(head.Branch, upstream: null);
            }

            await RunningAsync(repository, token);
            var config = await session.ReadConfigAsync(token);
            var plan = PullPlan.Read(config, head.Branch, mode);
            EnsureKeepsBranches(repository, config, [head.UpstreamRemote]);
            var forkPoint = plan.Rebases ? await ForkPointAsync(session, head, token) : null;
            await FetchAsync(session, ["fetch", "--progress", "--no-recurse-submodules", head.UpstreamRemote], new WriteInput(null, timeout, Progress: progress), isPull: true, token);

            // The fetch can take long, and other programs work in the repository meanwhile.
            await session.HoldWorkingTreeAsync(token);
            await ExpectedBranch.EnsureAsync(session, head.Branch, token);
            var running = await RunningAsync(repository, token);
            var fetched = await FetchedToMergeAsync(repository, token);
            var stashes = await AutoStash.IsSetAsync(session, plan.Rebases ? "rebase" : "merge", isPull: true, token);
            await EnsureNothingInTheWayAsync(session, plan, fetched, stashes, token);
            var command = await CommandAsync(session, plan, fetched, forkPoint, stashes, token);
            if (!fetched.SequenceEqual(await FetchedToMergeAsync(repository, token), StringComparer.Ordinal))
            {
                throw new GitRefusedException("Nothing was merged: another program fetched into this repository meanwhile. Pull again.");
            }

            // Stopped from here on, git would leave half of the files behind.
            token.ThrowIfCancellationRequested();
            token = CancellationToken.None;
            progress?.StartWriting();
            var input = new WriteInput(null, timeout, OperationService.StopExitCodes, progress, [RebaseSteps.KeepCommentLines], ReflogAction: "pull");
            var result = await NetworkAsync(session, command, input, token);

            if (result.ExitCode == 0)
            {
                return new PullResult(null);
            }

            var failure = new GitCommandFailedException(string.Join(' ', command), result.ExitCode, result.StandardError);
            if (PullNotFastForwardException.IsNotFastForward(result.StandardError))
            {
                throw new PullNotFastForwardException(head.Branch, result.StandardError.Trim(), failure);
            }

            if (running is null && await OperationService.StoppedAtConflictAsync(session, repository, result, token) is { } operation)
            {
                return new PullResult(operation);
            }

            if (EarlierCommitsMissingException.MayExplain(result.StandardError) && await EarlierCommits.ExplainUnrelatedAsync(session, failure, token) is { } missing)
            {
                throw missing;
            }

            throw new GitRefusedException(result.Messages(), failure);
        }, cancellationToken);
    }

    /// <summary>
    /// Pushes the current branch: to its upstream when that has the same name, or to <paramref name="remote"/> under
    /// the branch's own name, which then becomes the upstream.
    /// </summary>
    /// <param name="writer">Runs the write.</param>
    /// <param name="repository">The repository.</param>
    /// <param name="branch">The branch the user saw as the current one; null for whichever is.</param>
    /// <param name="remote">A configured remote for a branch without a matching upstream; null to push to the upstream.</param>
    /// <param name="commit">The commit that the user saw as the last one of the branch; null for whichever is.</param>
    /// <param name="forceWithLease">Replace the remote branch, but only if it is still where this repository last fetched it and that commit is part of the local branch.</param>
    /// <param name="progress">Receives git's progress lines.</param>
    /// <param name="timeout">Time limit of the transfer, the <c>pre-push</c> hook included.</param>
    /// <param name="cancellationToken">Cancels the push.</param>
    /// <exception cref="ArgumentException">The remote is not configured.</exception>
    /// <exception cref="NoCurrentBranchException">HEAD is not on a branch with commits.</exception>
    /// <exception cref="BranchChangedException">Another branch than the given one is checked out.</exception>
    /// <exception cref="BranchMovedException">The branch is at another commit than the given one.</exception>
    /// <exception cref="RefFileSharedException">git takes another branch for the current one, whose name differs only in letter case.</exception>
    /// <exception cref="UpstreamMissingException">No remote was given and the branch has no upstream of the same name.</exception>
    /// <exception cref="EarlierCommitsMissingException">The push would delete commits from the remote that a shallow clone does not have.</exception>
    /// <exception cref="PushRejectedException">The remote refused the branch.</exception>
    /// <exception cref="RemoteAuthenticationFailedException">The remote refused or needed credentials.</exception>
    /// <exception cref="GitRefusedException">git failed and said why.</exception>
    public static Task<PushResult> PushAsync(
        RepositoryWriter writer,
        RepositoryContext repository,
        string? branch,
        string? remote,
        string? commit,
        bool forceWithLease,
        IProgress<string>? progress,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        return writer.RunNetworkAsync(repository, async (session, token) =>
        {
            var head = await RequireHeadAsync(session, branch, token);
            RefName.ValidateBranch(head.Branch);
            var source = "refs/heads/" + head.Branch;
            if (commit is not null && await session.ResolveAsync(source + "^{commit}", token) != commit)
            {
                throw new BranchMovedException(head.Branch, "pushed");
            }

            var refspec = source + ":" + source;
            List<string> command = ["push", "--progress", "--porcelain", "--no-recurse-submodules"];
            if (remote is null)
            {
                if (head.UpstreamRemote is null || head.UpstreamRemote == "." || head.UpstreamRef != source)
                {
                    throw new UpstreamMissingException(head.Branch, head.UpstreamDisplay);
                }

                remote = head.UpstreamRemote;
            }
            else
            {
                await EnsureRemoteAsync(session, remote, token);
                if (!(head.UpstreamRemote == remote && head.UpstreamRef == source))
                {
                    command.Add("--set-upstream");
                }
            }

            if (forceWithLease)
            {
                var tracking = await TrackingRefAsync(session, remote, source, token);
                command.AddRange(await LeaseAsync(session, source, tracking, token));
                if (tracking is not null)
                {
                    await EarlierCommits.EnsureAreHereForPushAsync(session, source, tracking, token);
                }
            }

            command.AddRange([remote, refspec]);

            var result = await NetworkAsync(session, command, new WriteInput(null, timeout, ConfigExitCodes, progress), token);
            var statuses = PushStatus.Parse(result.StandardOutput.Span);
            if (statuses.FirstOrDefault(status => status.Flag == '!') is { } rejected)
            {
                var replaced = rejected.Rejection == PushRejection.NonFastForward ? await FindReplacedAsync(session, remote, source, token) : null;
                throw new PushRejectedException(head.Branch, rejected.Rejection, result.Messages(), replaced);
            }

            if (result.ExitCode != 0)
            {
                var failure = new GitCommandFailedException(string.Join(' ', command), result.ExitCode, result.StandardError);
                throw RemoteAuthenticationFailedException.IsAuthenticationFailure(result.StandardError)
                    ? new RemoteAuthenticationFailedException(result.StandardError.Trim(), failure)
                    : new GitRefusedException(result.Messages(), failure);
            }

            return new PushResult(remote, head.Branch, statuses.Count > 0 && statuses.All(status => status.Flag == '='));
        }, cancellationToken);
    }

    /// <returns>The ref that says where the remote branch was at the last fetch; null when there is none.</returns>
    private static async Task<string?> TrackingRefAsync(WriteSession session, string remote, string branch, CancellationToken cancellationToken) =>
        FetchTargets.TrackingRefOf(await session.ReadConfigAsync(cancellationToken), remote, branch) is { } tracking
        && await session.ResolveAsync(tracking, cancellationToken) is not null
            ? tracking
            : null;

    /// <summary>
    /// The options of a forced push: the remote branch must still be where this repository saw it last, and the local branch
    /// must have had that commit. Burl looks for it itself where git cannot, and then names the commit that it has found.
    /// </summary>
    private static async Task<IReadOnlyList<string>> LeaseAsync(WriteSession session, string branch, string? tracking, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> byGit = ["--force-with-lease", "--force-if-includes"];
        if (tracking is null || session.Repository.Capabilities.ForceIfIncludesWithoutReflog)
        {
            return byGit;
        }

        try
        {
            return await session.ResolveAsync(tracking, cancellationToken) is { } seen
                && (await ReflogAsync(session, tracking, cancellationToken)).Count == 0
                && await HasHadAsync(session, branch, seen, cancellationToken)
                    ? [$"--force-with-lease={branch}:{seen}"]
                    : byGit;
        }
        catch (GitCommandFailedException)
        {
            return byGit;
        }
    }

    /// <summary>
    /// Whether a commit was a part of a branch by its reflog, which is what git looks at. The branch itself does not count:
    /// another program may move it before the push.
    /// </summary>
    private static async Task<bool> HasHadAsync(WriteSession session, string branch, string commit, CancellationToken cancellationToken)
    {
        var tips = await ReflogAsync(session, branch, cancellationToken);
        if (tips.Contains(commit))
        {
            return true;
        }

        using var input = new MemoryStream(Encoding.ASCII.GetBytes(string.Concat(tips.Select(tip => $"^{tip}\n").Prepend(commit + "\n"))));
        var missing = await session.ReadAsync(["rev-list", "--max-count=1", "--stdin"], input, cancellationToken);
        return missing.StandardOutput.IsEmpty;
    }

    /// <summary>The commits where a ref has been. For a ref without a reflog git shows that of another one with a similar name.</summary>
    private static async Task<IReadOnlySet<string>> ReflogAsync(WriteSession session, string name, CancellationToken cancellationToken)
    {
        var moves = await session.ReadAsync(["log", "-z", "--walk-reflogs", "--format=tformat:%H %gD", name, "--"], cancellationToken);
        return Encoding.UTF8.GetString(moves.StandardOutput.Span).Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(move => move.Split(' ', 2))
            .Where(move => move[1].StartsWith(name + "@{", StringComparison.Ordinal))
            .Select(move => move[0])
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>What a forced push would delete. It is only forced while the remote branch is where the tracking ref says.</summary>
    /// <returns><see langword="null"/> when git cannot tell; the refusal of the push is what the user has to see.</returns>
    private static async Task<ReplacedCommits?> FindReplacedAsync(WriteSession session, string remote, string branch, CancellationToken cancellationToken)
    {
        try
        {
            if (await TrackingRefAsync(session, remote, branch, cancellationToken) is not { } tracking)
            {
                return null;
            }

            var replaced = await CommitList.ReadAsync(arguments => session.ReadAsync(arguments, cancellationToken), [tracking, "^" + branch]);
            var common = await session.ReadAsync(["merge-base", branch, tracking], ConfigExitCodes, cancellationToken);
            return new ReplacedCommits(replaced.Count, replaced.Latest, common.ExitCode != 0);
        }
        catch (GitException)
        {
            return null;
        }
    }

    internal static IReadOnlyList<RemoteInfo> Remotes(IReadOnlyList<ConfigEntry> entries)
    {
        var remotes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry.Key.StartsWith("remote.", StringComparison.Ordinal)
                && entry.Key.EndsWith(".url", StringComparison.Ordinal)
                && entry.Key.Length > "remote..url".Length
                && entry.Value is { Length: > 0 } url)
            {
                remotes[entry.Key["remote.".Length..^".url".Length]] = RemoteUrl.WithoutCredentials(url);
            }
        }

        return [.. remotes.Select(remote => new RemoteInfo(remote.Key, remote.Value))];
    }

    private static async Task EnsureRemoteAsync(WriteSession session, string remote, CancellationToken cancellationToken) =>
        EnsureIsConfigured(await session.ReadConfigAsync(cancellationToken), remote);

    /// <exception cref="ArgumentException">The configuration has no such remote.</exception>
    internal static void EnsureIsConfigured(IReadOnlyList<ConfigEntry> config, string remote)
    {
        ArgumentException.ThrowIfNullOrEmpty(remote);
        if (!Remotes(config).Any(candidate => candidate.Name == remote))
        {
            throw new ArgumentException($"There is no remote '{remote}'.", nameof(remote));
        }
    }

    /// <returns>An operation in progress that git pulls in spite of.</returns>
    /// <exception cref="OperationInProgressException">A merge or cherry-pick waits for its commit.</exception>
    private static async Task<OperationInProgress?> RunningAsync(RepositoryContext repository, CancellationToken cancellationToken) =>
        await StatusService.DetectOperationAsync(repository, cancellationToken) switch
        {
            (OperationInProgress.Merge or OperationInProgress.CherryPick) and var running => throw new OperationInProgressException(running, "pull"),
            var running => running,
        };

    /// <summary>
    /// The commit the branch started from, when the remote branch has been rewritten since. Its commits are not the user's
    /// own, so a rebase must not bring them back.
    /// </summary>
    /// <returns><see langword="null"/> when git finds none, also because the remote branch was never fetched.</returns>
    private static async Task<string?> ForkPointAsync(WriteSession session, HeadBranch head, CancellationToken cancellationToken) =>
        head.TrackingRef is null
            ? null
            : FirstLine(await session.ReadAsync(["merge-base", "--fork-point", head.TrackingRef, "refs/heads/" + head.Branch], ForkPointExitCodes, cancellationToken));

    private static async Task<IReadOnlyList<string>> CommandAsync(WriteSession session, PullPlan plan, IReadOnlyList<string> fetched, string? forkPoint, bool stashes, CancellationToken cancellationToken)
    {
        if (!plan.Rebases)
        {
            return plan.Merge(stashes);
        }

        if (fetched is not [var onto])
        {
            throw new GitRefusedException("The upstream has several branches. git can merge them, but not rebase onto them.");
        }

        if (await IsAncestorAsync(session, "HEAD", onto, cancellationToken))
        {
            return plan.Merge(stashes);
        }

        var upstream = forkPoint is null || await IsAncestorAsync(session, forkPoint, onto, cancellationToken) ? onto : forkPoint;
        await EarlierCommits.EnsureAreHereForRebaseAsync(session, upstream, cancellationToken);
        return plan.Rebase(onto, upstream, stashes);
    }

    private static async Task<bool> IsAncestorAsync(WriteSession session, string commit, string descendant, CancellationToken cancellationToken) =>
        (await session.ReadAsync(["merge-base", "--is-ancestor", commit, descendant], ConfigExitCodes, cancellationToken)).ExitCode == 0;

    private static string? FirstLine(GitResult result) =>
        Encoding.ASCII.GetString(result.StandardOutput.Span).Split('\n') is [{ Length: > 0 } line, ..] ? line : null;

    /// <exception cref="FilesInTheWayException">git would overwrite files that it does not track.</exception>
    private static async Task EnsureNothingInTheWayAsync(WriteSession session, PullPlan plan, IReadOnlyList<string> fetched, bool stashes, CancellationToken cancellationToken)
    {
        foreach (var commit in fetched)
        {
            if (plan.Rebases && !await IsAncestorAsync(session, "HEAD", commit, cancellationToken))
            {
                await FilesInTheWay.EnsureNoneForRebaseAsync(session, commit, isPull: true, cancellationToken);
            }
            else
            {
                await FilesInTheWay.EnsureNoneForMergeAsync(session, commit, plan.MergeFastForward, stashes, cancellationToken);
            }
        }
    }

    /// <summary>
    /// What the pull is going to merge, as the fetch noted it: lines <c>&lt;commit&gt; TAB TAB &lt;description&gt;</c>; the others say
    /// <c>not-for-merge</c>.
    /// </summary>
    /// <exception cref="GitRefusedException">The branch is gone on the remote.</exception>
    private static async Task<IReadOnlyList<string>> FetchedToMergeAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> commits = [.. (await ReadFetchHeadAsync(repository, cancellationToken)).Where(fields => fields is [_, "", ..]).Select(fields => fields[0])];
        return commits.Count > 0 ? commits : throw new GitRefusedException("The remote does not have the upstream branch any more. Nothing was merged.");
    }

    private static async Task<IEnumerable<string[]>> ReadFetchHeadAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        var path = repository.Files.Combine(repository.GitDirectory, "FETCH_HEAD");
        var file = await repository.Files.ReadAsync(path, MaxFetchHeadBytes, cancellationToken);
        var content = file.Content ?? throw new GitOutputException($"'{path}' cannot be read, so it is not known what was fetched.");
        return Encoding.UTF8.GetString(content).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split('\t'));
    }

    private static async Task<HeadBranch> RequireHeadAsync(WriteSession session, string? expected, CancellationToken cancellationToken)
    {
        await EnsureHeadIsStoredAsync(session, cancellationToken);
        var head = await ReadHeadAsync(session, cancellationToken) ?? throw new NoCurrentBranchException();
        if (expected is not null)
        {
            ExpectedBranch.Ensure(expected, head.Branch);
        }

        return head;
    }

    /// <exception cref="RefFileSharedException">git has the current branch under another name, or takes another one for it.</exception>
    private static async Task EnsureHeadIsStoredAsync(WriteSession session, CancellationToken cancellationToken)
    {
        var name = await session.ReadAsync(["symbolic-ref", "--quiet", "HEAD"], ConfigExitCodes, cancellationToken);
        if (Encoding.UTF8.GetString(name.StandardOutput.Span).Trim() is { Length: > 0 } head)
        {
            await SharedRefFiles.EnsureIsOwnAsync(session, head, cancellationToken);
        }
    }

    private static async Task<HeadBranch?> ReadHeadAsync(WriteSession session, CancellationToken cancellationToken)
    {
        var result = await session.ReadAsync(
            ["for-each-ref", "--format=%(HEAD)%00%(refname)%00%(upstream:remotename)%00%(upstream:remoteref)%00%(upstream:short)%00%(upstream)", "refs/heads/"],
            cancellationToken);
        foreach (var line in Encoding.UTF8.GetString(result.StandardOutput.Span).Split('\n'))
        {
            var fields = line.Split('\0');
            if (fields.Length == 6 && fields[0] == "*" && fields[1].StartsWith("refs/heads/", StringComparison.Ordinal))
            {
                return new HeadBranch(
                    fields[1]["refs/heads/".Length..],
                    fields[2].Length > 0 ? fields[2] : null,
                    fields[3].Length > 0 ? fields[3] : null,
                    fields[4].Length > 0 ? fields[4] : null,
                    fields[5].Length > 0 ? fields[5] : null);
            }
        }

        return null;
    }

    private static async Task FetchAsync(WriteSession session, IReadOnlyList<string> command, WriteInput input, bool isPull, CancellationToken cancellationToken)
    {
        try
        {
            await NetworkAsync(session, command, input, cancellationToken);
        }
        catch (GitRefusedException refused) when (refused.Output.Contains("unable to update local ref", StringComparison.Ordinal))
        {
            var names = await FetchedNamesThatCollideAsync(session.Repository, cancellationToken);
            if (names.Count > 0 && SharedRefFiles.IgnoresCase(session.Repository.CommonDirectory))
            {
                throw new RemoteNamesCollideException(names, isPull, refused);
            }

            throw;
        }
    }

    /// <summary>The fetch notes everything the remote has, also what it could not store: <c>branch 'name' of address</c>.</summary>
    private static async Task<IReadOnlyList<string>> FetchedNamesThatCollideAsync(RepositoryContext repository, CancellationToken cancellationToken) =>
        [.. (await ReadFetchHeadAsync(repository, cancellationToken))
            .Select(fields => fields[^1])
            .Distinct(StringComparer.Ordinal)
            .GroupBy(description => description, StringComparer.OrdinalIgnoreCase)
            .Where(same => same.Count() > 1)
            .SelectMany(same => same)
            .Select(description => description.Split('\'') is [_, var name, _, ..] ? name : description)];

    private static async Task<GitResult> NetworkAsync(WriteSession session, IReadOnlyList<string> command, WriteInput input, CancellationToken cancellationToken)
    {
        try
        {
            return await session.RunAsync(command, input, cancellationToken);
        }
        catch (GitCommandFailedException failed) when (RemoteAuthenticationFailedException.IsAuthenticationFailure(failed.StandardError))
        {
            throw new RemoteAuthenticationFailedException(failed.StandardError.Trim(), failed);
        }
        catch (GitCommandFailedException failed)
        {
            throw new GitRefusedException(failed.StandardError.Trim(), failed);
        }
    }

    private sealed record HeadBranch(string Branch, string? UpstreamRemote, string? UpstreamRef, string? UpstreamDisplay, string? TrackingRef);
}
