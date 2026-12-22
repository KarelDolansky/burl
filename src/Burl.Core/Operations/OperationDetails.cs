using Burl.Core.Repositories;

namespace Burl.Core.Operations;

/// <summary>What the merge or rebase in progress is doing, from the state files git keeps in the git directory.</summary>
/// <param name="Operation">The operation in progress, or null.</param>
/// <param name="MergeHead">Merge: the commit being merged.</param>
/// <param name="Message">Merge: the message git prepared for the merge commit, without comment lines.</param>
/// <param name="Branch">Rebase: the branch being rebased (without <c>refs/heads/</c>), null for a detached HEAD.</param>
/// <param name="Onto">Rebase: the commit the branch is rebased onto.</param>
/// <param name="Step">Rebase: the number of the commit being applied, from 1.</param>
/// <param name="Total">Rebase: the number of commits to apply.</param>
/// <param name="StoppedAt">Rebase: the commit the rebase stopped at, null when none.</param>
public sealed record OperationDetails(
    OperationInProgress? Operation,
    string? MergeHead,
    string? Message,
    string? Branch,
    string? Onto,
    int? Step,
    int? Total,
    string? StoppedAt)
{
    /// <summary>Reads the state files; reading starts no git process.</summary>
    /// <param name="gitDirectory">The worktree's git directory.</param>
    public static OperationDetails Read(string gitDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(gitDirectory);
        var operation = StatusService.DetectOperation(gitDirectory);
        switch (operation)
        {
            case OperationInProgress.Merge:
                return new OperationDetails(
                    operation,
                    FirstLine(Path.Combine(gitDirectory, "MERGE_HEAD")),
                    MergeMessage(Path.Combine(gitDirectory, "MERGE_MSG")),
                    null,
                    null,
                    null,
                    null,
                    null);
            case OperationInProgress.Rebase:
                var merge = Path.Combine(gitDirectory, "rebase-merge");
                var state = Directory.Exists(merge) ? merge : Path.Combine(gitDirectory, "rebase-apply");
                var isMerge = state == merge;
                var head = FirstLine(Path.Combine(state, "head-name"));
                return new OperationDetails(
                    operation,
                    null,
                    null,
                    head is not null && head.StartsWith("refs/heads/", StringComparison.Ordinal) ? head["refs/heads/".Length..] : null,
                    FirstLine(Path.Combine(state, "onto")),
                    Number(Path.Combine(state, isMerge ? "msgnum" : "next")),
                    Number(Path.Combine(state, isMerge ? "end" : "last")),
                    FirstLine(Path.Combine(gitDirectory, "REBASE_HEAD")));
            default:
                return new OperationDetails(operation, null, null, null, null, null, null, null);
        }
    }

    private static string? FirstLine(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        using var reader = new StreamReader(path);
        var line = reader.ReadLine()?.Trim();
        return string.IsNullOrEmpty(line) ? null : line;
    }

    private static int? Number(string path) =>
        int.TryParse(FirstLine(path), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : null;

    private static string? MergeMessage(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        var lines = File.ReadAllLines(path).Where(line => !line.StartsWith('#'));
        var message = string.Join('\n', lines).Trim();
        return message.Length == 0 ? null : message;
    }
}
