using System.Text;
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
        return new RepositorySummary(status.Branch, DetectOperation(repository.GitDirectory), counts);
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
    public static OperationInProgress? DetectOperation(string gitDirectory)
    {
        if (Directory.Exists(Path.Combine(gitDirectory, "rebase-merge")))
        {
            return OperationInProgress.Rebase;
        }

        var rebaseApply = Path.Combine(gitDirectory, "rebase-apply");
        if (Directory.Exists(rebaseApply))
        {
            return File.Exists(Path.Combine(rebaseApply, "applying")) ? OperationInProgress.ApplyMailbox : OperationInProgress.Rebase;
        }

        if (File.Exists(Path.Combine(gitDirectory, "MERGE_HEAD")))
        {
            return OperationInProgress.Merge;
        }

        if (File.Exists(Path.Combine(gitDirectory, "CHERRY_PICK_HEAD")))
        {
            return OperationInProgress.CherryPick;
        }

        if (File.Exists(Path.Combine(gitDirectory, "REVERT_HEAD")))
        {
            return OperationInProgress.Revert;
        }

        return File.Exists(Path.Combine(gitDirectory, "BISECT_LOG")) ? OperationInProgress.Bisect : null;
    }
}
