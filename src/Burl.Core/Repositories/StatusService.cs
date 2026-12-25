using System.Text;
using Burl.Core.Files;
using Burl.Core.Models;
using Burl.Core.Operations;
using Burl.Core.Parsing;

namespace Burl.Core.Repositories;

/// <summary>What a repository is on and what changed in it.</summary>
public static class StatusService
{
    /// <summary>Status with untracked directories collapsed (their contents load on expand).</summary>
    public static async Task<RepositoryStatus> GetStatusAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (repository.IsBare)
        {
            return new RepositoryStatus(await GetBareBranchAsync(repository, cancellationToken), null, new ChangeCounts(0, 0, 0, 0), []);
        }

        var status = repository.Runner.RunAsync(
            repository.Request("status", "--porcelain=v2", "-z", "--branch", "--untracked-files=normal"),
            cancellationToken);
        var operation = DetectOperationAsync(repository, cancellationToken);
        await Task.WhenAll(status, operation);
        var (branch, entries) = StatusParser.Parse(status.Result.StandardOutput.Span);
        return new RepositoryStatus(branch, operation.Result, Count(entries), entries);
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
        var files = repository.Files;
        var gitDirectory = repository.GitDirectory;
        var tables = OperationHead.TablesIn(files, gitDirectory);
        string Marker(params string[] path) => files.Combine(gitDirectory, path);
        var existing = await files.ExistingAsync(
            [Marker("rebase-merge"), Marker("rebase-apply"), Marker("rebase-apply", "applying"), Marker(OperationHead.Merge), Marker(OperationHead.CherryPick), Marker(OperationHead.Revert), SequencerTodo.PathIn(files, gitDirectory), Marker("BISECT_LOG"), tables],
            cancellationToken);
        async Task<bool> HasHeadAsync(string name) =>
            existing.Contains(Marker(name))
            || (existing.Contains(tables) && await OperationHead.ReadFromTablesAsync(repository, name, cancellationToken) is not null);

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

        if (await HasHeadAsync(OperationHead.CherryPick))
        {
            return OperationInProgress.CherryPick;
        }

        if (await HasHeadAsync(OperationHead.Revert))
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
