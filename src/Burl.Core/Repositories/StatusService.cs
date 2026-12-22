using System.Text;
using Burl.Core.Files;
using Burl.Core.Models;
using Burl.Core.Parsing;

namespace Burl.Core.Repositories;

/// <summary>Working-tree status and the repository summary.</summary>
public static class StatusService
{
    /// <summary>Status with untracked directories collapsed (their contents load on expand).</summary>
    /// <exception cref="ArgumentException">The repository is bare.</exception>
    public static async Task<RepositoryStatus> GetStatusAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (repository.IsBare)
        {
            throw new ArgumentException("A bare repository has no working tree.");
        }

        var result = await repository.Runner.RunAsync(
            repository.Request("status", "--porcelain=v2", "-z", "--branch", "--untracked-files=normal"),
            cancellationToken);
        return StatusParser.Parse(result.StandardOutput.Span);
    }

    public static async Task<RepositorySummary> GetSummaryAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        if (repository.IsBare)
        {
            return new RepositorySummary(await GetBareBranchAsync(repository, cancellationToken), null, new ChangeCounts(0, 0, 0, 0));
        }

        var status = await GetStatusAsync(repository, cancellationToken);
        var entries = status.Entries;
        var counts = new ChangeCounts(
            Staged: entries.Count(e => e.Kind is (StatusEntryKind.Changed or StatusEntryKind.RenamedOrCopied) && e.Index != FileChange.Unmodified),
            Unstaged: entries.Count(e => e.Kind is (StatusEntryKind.Changed or StatusEntryKind.RenamedOrCopied) && e.Worktree != FileChange.Unmodified),
            Untracked: entries.Count(e => e.Kind == StatusEntryKind.Untracked),
            Conflicted: entries.Count(e => e.Kind == StatusEntryKind.Unmerged));
        return new RepositorySummary(status.Branch, await DetectOperationAsync(repository, cancellationToken), counts);
    }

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

    /// <summary>The marker files git leaves in the git directory while an operation waits for the user.</summary>
    public static Task<OperationInProgress?> DetectOperationAsync(RepositoryContext repository, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repository);
        return DetectOperationAsync(repository.Files, repository.GitDirectory, cancellationToken);
    }

    /// <inheritdoc cref="DetectOperationAsync(RepositoryContext, CancellationToken)"/>
    public static async Task<OperationInProgress?> DetectOperationAsync(IRepositoryFiles files, string gitDirectory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(files);
        string Marker(params string[] path) => files.Combine(gitDirectory, path);
        var existing = await files.ExistingAsync(
            [Marker("rebase-merge"), Marker("rebase-apply"), Marker("rebase-apply", "applying"), Marker("MERGE_HEAD"), Marker("CHERRY_PICK_HEAD"), Marker("REVERT_HEAD"), Marker("BISECT_LOG")],
            cancellationToken);
        if (existing.Contains(Marker("rebase-merge")))
        {
            return OperationInProgress.Rebase;
        }

        if (existing.Contains(Marker("rebase-apply")))
        {
            return existing.Contains(Marker("rebase-apply", "applying")) ? OperationInProgress.ApplyMailbox : OperationInProgress.Rebase;
        }

        if (existing.Contains(Marker("MERGE_HEAD")))
        {
            return OperationInProgress.Merge;
        }

        if (existing.Contains(Marker("CHERRY_PICK_HEAD")))
        {
            return OperationInProgress.CherryPick;
        }

        if (existing.Contains(Marker("REVERT_HEAD")))
        {
            return OperationInProgress.Revert;
        }

        return existing.Contains(Marker("BISECT_LOG")) ? OperationInProgress.Bisect : null;
    }
}
