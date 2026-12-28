using System.Text;
using Burl.Core.Files;
using Burl.Core.Git;
using Burl.Core.Models;
using Burl.Core.Operations;
using Burl.Core.Parsing;
using Burl.Core.Writing;

namespace Burl.Core.Repositories;

/// <summary>What a repository is on and what changed in it.</summary>
public static class StatusService
{
    /// <summary>What git calls a current branch whose file names no commit.</summary>
    private const string UnknownBranch = "(unknown)";

    private const string Heads = "refs/heads/";

    /// <summary>What git prints for a HEAD that points to a ref outside of <c>refs/heads/</c>; on Windows in upper case.</summary>
    private const string RefWithoutName = "(null)";

    private static readonly IReadOnlySet<int> RefExitCodes = new HashSet<int> { 0, 1, 128 };

    /// <summary>Status with untracked directories collapsed (their contents load on expand).</summary>
    /// <exception cref="HeadUnreadableException">git cannot read the commit that is checked out.</exception>
    /// <exception cref="ConfigDamagedException">git cannot read it, because it does not know the format any more.</exception>
    /// <exception cref="IndexDamagedException">The index is damaged, also when git does not notice it.</exception>
    public static async Task<RepositoryStatus> GetStatusAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (repository.IsBare)
        {
            return new RepositoryStatus(await GetBareBranchAsync(repository, cancellationToken), null, null, new ChangeCounts(0, 0, 0, 0), []);
        }

        var status = repository.Runner.RunAsync(
            repository.Request("status", "--porcelain=v2", "-z", "--branch", "--untracked-files=normal"),
            cancellationToken);
        var state = ReadStateAsync(repository, cancellationToken);
        var index = repository.IsRemote ? Task.CompletedTask : repository.Index.EnsureWholeAsync(cancellationToken);
        try
        {
            await Task.WhenAll(status, state, index);
        }
        catch (GitCommandFailedException)
        {
            if (await UnreadableHead.FindAsync(repository, cancellationToken) is { } damaged)
            {
                throw damaged;
            }

            throw;
        }

        var (branch, entries) = StatusParser.Parse(status.Result.StandardOutput.Span);
        if (RefWithoutName.Equals(branch.Head, StringComparison.OrdinalIgnoreCase))
        {
            branch = branch with { Head = await ReadHeadNameAsync(repository, cancellationToken) ?? RefWithoutName };
        }

        if (branch is { IsUnborn: true, Head: { } name })
        {
            DamagedConfigFile.EnsureNone(repository);
            if ((name == UnknownBranch || await UnreadableHead.HadCommitsAsync(repository, Heads + name, cancellationToken))
                && await UnreadableHead.FindAsync(repository, cancellationToken) is { } unreadable)
            {
                throw unreadable;
            }
        }

        return new RepositoryStatus(branch, state.Result.Operation, state.Result.LeftStash, Count(entries), entries);
    }

    private static ChangeCounts Count(IReadOnlyList<StatusEntry> entries) => new(
        Staged: entries.Count(e => e.Kind is (StatusEntryKind.Changed or StatusEntryKind.RenamedOrCopied) && e.Index != FileChange.Unmodified),
        Unstaged: entries.Count(e => e.Kind is (StatusEntryKind.Changed or StatusEntryKind.RenamedOrCopied) && e.Worktree != FileChange.Unmodified),
        Untracked: entries.Count(e => e.Kind == StatusEntryKind.Untracked),
        Conflicted: entries.Count(e => e.Kind == StatusEntryKind.Unmerged));

    /// <summary>HEAD of a repository without a working tree; an unborn HEAD reports neither commit nor branch.</summary>
    private static async Task<BranchStatus> GetBareBranchAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        var commit = await RevParseAsync(repository, ["--verify", "--quiet", "HEAD^{commit}"], cancellationToken);
        if (commit is null)
        {
            return new BranchStatus(null, null, null, null, null);
        }

        var head = await RevParseAsync(repository, ["--symbolic-full-name", "HEAD"], cancellationToken);
        var branch = head is not null && head.StartsWith("refs/heads/", StringComparison.Ordinal) ? head["refs/heads/".Length..] : null;
        return new BranchStatus(commit, branch, null, null, null);
    }

    private static async Task<string?> ReadHeadNameAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        var result = await repository.Runner.RunAsync(
            repository.Request("symbolic-ref", "--quiet", "HEAD") with { SuccessExitCodes = RefExitCodes },
            cancellationToken);
        return HeadPosition.ShortName(Encoding.UTF8.GetString(result.StandardOutput.Span).Trim());
    }

    private static async Task<string?> RevParseAsync(RepositoryContext repository, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var result = await repository.Runner.RunAsync(
            repository.Request(["rev-parse", .. arguments]) with { SuccessExitCodes = new HashSet<int> { 0, 1 } },
            cancellationToken);
        var output = Encoding.UTF8.GetString(result.StandardOutput.Span).Trim();
        return result.ExitCode == 0 && output.Length > 0 ? output : null;
    }

    /// <summary>What git leaves in the git directory while an operation waits for the user.</summary>
    public static async Task<OperationInProgress?> DetectOperationAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return await DetectOperationAsync(repository, await ReadMarkersAsync(repository, cancellationToken), cancellationToken);
    }

    private static async Task<(OperationInProgress? Operation, string? LeftStash)> ReadStateAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        var existing = await ReadMarkersAsync(repository, cancellationToken);
        var operation = await DetectOperationAsync(repository, existing, cancellationToken);
        var hasStash = existing.Contains(MarkerOf(repository, OperationHead.MergeAutoStash));
        return (operation, hasStash ? await AutoStash.ReadLeftBehindAsync(repository, cancellationToken) : null);
    }

    private static string MarkerOf(RepositoryContext repository, params string[] path) => repository.Files.Combine(repository.GitDirectory, path);

    /// <summary>
    /// The files that tell what is in progress, in one call for a repository on a server. With the reftable format some are
    /// refs in its tables, which are added as if they were files.
    /// </summary>
    private static async Task<IReadOnlySet<string>> ReadMarkersAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        string Marker(params string[] path) => MarkerOf(repository, path);
        var tables = OperationHead.TablesIn(repository.Files, repository.GitDirectory);
        var existing = await repository.Files.ExistingAsync(
            [
                Marker("rebase-merge"),
                Marker("rebase-apply"),
                Marker("rebase-apply", "applying"),
                Marker(OperationHead.Merge),
                Marker(OperationHead.CherryPick),
                Marker(OperationHead.Revert),
                Marker(OperationHead.MergeAutoStash),
                SequencerTodo.PathIn(repository.Files, repository.GitDirectory),
                Marker("BISECT_LOG"),
                tables,
            ],
            cancellationToken);
        return existing.Contains(tables)
            ? existing.Union((await OperationHead.ReadTablesAsync(repository, cancellationToken)).Keys.Select(name => Marker(name))).ToHashSet(StringComparer.Ordinal)
            : existing;
    }

    private static async Task<OperationInProgress?> DetectOperationAsync(RepositoryContext repository, IReadOnlySet<string> existing, CancellationToken cancellationToken)
    {
        var files = repository.Files;
        var gitDirectory = repository.GitDirectory;
        string Marker(params string[] path) => MarkerOf(repository, path);

        if (existing.Contains(Marker("rebase-merge")))
        {
            return OperationInProgress.Rebase;
        }

        if (existing.Contains(Marker("rebase-apply")))
        {
            return existing.Contains(Marker("rebase-apply", "applying")) ? OperationInProgress.ApplyMailbox : OperationInProgress.Rebase;
        }

        if (existing.Contains(Marker(OperationHead.Merge)))
        {
            return OperationInProgress.Merge;
        }

        if (existing.Contains(Marker(OperationHead.CherryPick)))
        {
            return OperationInProgress.CherryPick;
        }

        if (existing.Contains(Marker(OperationHead.Revert)))
        {
            return OperationInProgress.Revert;
        }

        // Several commits are being applied and the one git stopped at is committed: the rest waits for a continue.
        if (existing.Contains(SequencerTodo.PathIn(files, gitDirectory))
            && await SequencerTodo.ReadAsync(files, gitDirectory, cancellationToken) is [var next, ..])
        {
            return next.StartsWith("revert ", StringComparison.Ordinal) ? OperationInProgress.Revert : OperationInProgress.CherryPick;
        }

        return existing.Contains(Marker("BISECT_LOG")) ? OperationInProgress.Bisect : null;
    }
}
