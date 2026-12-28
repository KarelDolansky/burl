using System.Globalization;
using System.Text;
using Burl.Core.Repositories;

namespace Burl.Core.Operations;

/// <summary>How the user goes on with an operation in progress.</summary>
internal enum OperationStep
{
    /// <summary>Makes a commit: the one that a merge, cherry-pick or revert waits for.</summary>
    Commit,

    /// <summary>Lets git go on with the commits that remain, also without the one it stopped at.</summary>
    Continue,

    Abort,
}

/// <summary>
/// Looks for state files of an operation in progress that a power failure left empty: git writes them without waiting for
/// the disk. It takes an empty one for an answer and ends with success: a merge gets a commit without the merged one, a
/// rebase leaves out the commits that remain, and changes that were put aside do not come back.
/// </summary>
internal static class DamagedOperation
{
    private const string DetachedHead = "detached HEAD";
    private const long MaxBytes = 16 * 1024 * 1024;

    private const string ChangesStayAside = "git would not bring back your changes that it put aside when the operation started.";
    private const string FindChanges = "'git fsck --lost-found' lists their commit, whose message ends with 'autostash', and 'git stash store' adds it to the stashes. Delete the file then.";
    private const string DeleteFile = "Delete the file, then commit or discard the changes.";
    private const string AbortRebase = "Abort the rebase, which keeps copies of your files, and start it again.";
    private const string QuitRebase = "'git rebase --quit' ends the rebase and adds changes that were put aside to the stashes. The branch is where it was before.";

    /// <exception cref="OperationDamagedException">git would do something else than the user expects.</exception>
    public static async Task EnsureNoneAsync(RepositoryContext repository, OperationInProgress operation, OperationStep step, CancellationToken cancellationToken)
    {
        var files = new StateFileReader(repository, operation, cancellationToken);
        switch (operation)
        {
            case OperationInProgress.Merge:
                await files.EnsureNamesCommitsAsync([OperationHead.MergeAutoStash], ChangesStayAside, FindChanges);
                if (step == OperationStep.Commit)
                {
                    await files.EnsureNamesCommitsAsync([OperationHead.Merge], "git would make a commit that is not a merge.", "Abort the merge, which keeps copies of your files, and merge again.");
                }

                break;
            case OperationInProgress.CherryPick:
                await files.EnsureNamesCommitsAsync([OperationHead.CherryPick], "git would not keep the author of the commit, and cannot abort the cherry-pick.", DeleteFile);
                break;
            case OperationInProgress.Revert:
                await files.EnsureNamesCommitsAsync([OperationHead.Revert], "git can neither finish nor abort the revert.", DeleteFile);
                break;
            case OperationInProgress.Rebase when step != OperationStep.Commit:
                await EnsureNoneOfRebaseAsync(files, step);
                break;
        }
    }

    private static async Task EnsureNoneOfRebaseAsync(StateFileReader files, OperationStep step)
    {
        foreach (var state in (string[])["rebase-merge", "rebase-apply"])
        {
            await files.EnsureNamesCommitsAsync([state, "autostash"], ChangesStayAside, FindChanges);
            foreach (var name in (string[])["orig-head", "onto"])
            {
                await files.EnsureNamesCommitsAsync([state, name], "git can neither continue nor abort the rebase.", QuitRebase);
            }

            if (step == OperationStep.Continue)
            {
                await files.EnsureAsync([state, "head-name"], NamesBranch, "git would leave the branch where it was before the rebase.", AbortRebase);
            }
        }

        if (step == OperationStep.Continue)
        {
            const string LeavesOut = "git would leave out the commits that remain.";

            // Older git counts the comments and empty lines of the list in the total, but not in the number of the step.
            var done = (await files.ReadAsync("rebase-merge", "done"))?.Count(character => character == '\n');
            var isAtLast = IsStep(
                await files.ReadAsync("rebase-merge", "msgnum"), await files.ReadAsync("rebase-merge", "end"), (current, last) => current == last || (current < last && done == last));
            await files.EnsureAsync(["rebase-merge", "git-rebase-todo"], content => isAtLast ? !content.Contains('\0', StringComparison.Ordinal) : HasText(content), LeavesOut, AbortRebase);
            await files.EnsureAsync(["rebase-apply", "next"], next => Number(next) is not null, "git would start again with the first commit.", AbortRebase);
            var next = await files.ReadAsync("rebase-apply", "next");
            await files.EnsureAsync(["rebase-apply", "last"], last => IsStep(next, last, (current, all) => current <= all), LeavesOut, AbortRebase);
        }
    }

    private static bool NamesBranch(string content) => content.StartsWith("refs/", StringComparison.Ordinal) || content.Trim() == DetachedHead;

    private static bool HasText(string content) => !string.IsNullOrWhiteSpace(content) && !content.Contains('\0', StringComparison.Ordinal);

    private static bool IsStep(string? step, string? total, Func<int, int, bool> fits) =>
        Number(step) is { } current && Number(total) is { } last && fits(current, last);

    private static int? Number(string? content) =>
        int.TryParse(content?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;

    /// <summary>A file that is not there is no damage: git has not written it, or it fails without it.</summary>
    private sealed class StateFileReader(RepositoryContext repository, OperationInProgress operation, CancellationToken cancellationToken)
    {
        public async Task<string?> ReadAsync(params string[] path) =>
            (await repository.Files.ReadAsync(repository.Files.Combine(repository.GitDirectory, path), MaxBytes, cancellationToken)).Content is { } content
                ? Encoding.UTF8.GetString(content)
                : null;

        public Task EnsureNamesCommitsAsync(string[] path, string effect, string advice) =>
            EnsureAsync(path, content => content.Split('\n', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } lines && lines.All(line => OperationHead.IsCommitId(line.TrimEnd('\r'))), effect, advice);

        public async Task EnsureAsync(string[] path, Predicate<string> isWhole, string effect, string advice)
        {
            if (await ReadAsync(path) is { } content && !isWhole(content))
            {
                throw new OperationDamagedException(operation, string.Join('/', path), effect, advice);
            }
        }
    }
}

/// <summary>
/// A file in which git keeps the state of an operation in progress is empty or damaged, and git would go on as if nothing
/// were wrong. Nothing was done.
/// </summary>
/// <param name="operation">The operation in progress.</param>
/// <param name="file">The path of the file in the git directory.</param>
/// <param name="effect">What git would do, a sentence.</param>
/// <param name="advice">How to go on.</param>
public sealed class OperationDamagedException(OperationInProgress operation, string file, string effect, string advice)
    : Exception($"The file '{file}' in the git directory, in which git keeps the state of the {OperationNames.Of(operation)}, is empty or damaged, as after a power failure. Nothing was done: {effect} {advice}")
{
    public OperationInProgress Operation => operation;

    public string File => file;
}
